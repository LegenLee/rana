using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Projects;
using Rana.Api.Features.Roles;
using Rana.Api.Features.Tasks;
using Rana.Core.Entities;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.ProjectMembers;

/// <summary>RoleIds는 함께 줄 그 프로젝트의 역할이다. 생략하거나 비면 역할 없이(읽기만) 넣는다.</summary>
public sealed record AddMemberCommand(Guid UserId, IReadOnlyList<Guid>? RoleIds, bool IsProjectAdmin);

/// <summary>구성원 한 사람. 삭제된 사용자도 구성원으로 남아 보인다 (User.IsDeleted).</summary>
public sealed record MemberRow(
    User User,
    bool IsOwner,
    bool IsProjectAdmin,
    IReadOnlyList<RoleSummary> Roles,
    IReadOnlyList<MemberTagSummary> Tags,
    DateTime JoinedAt);

// 2026-12-16 바꾸는 일을 모두 프로젝트 잠금으로 묶음. Serializable과 재시도는 작업 쓰기가 몰리면 PostgreSQL에서 재시도 횟수를 넘겼음.
/// <summary>
/// 구성원 넣고 빼기, 프로젝트 관리자 임명과 해제, 프로젝트 역할 배정. HTTP는 모른다.
/// 모두 프로젝트를 관리하는 사람(관리자, 소유자, 프로젝트 관리자)만 하고, 스스로 나가기만 구성원 누구나 한다.
/// 바꾸는 일은 모두 프로젝트를 잠그고 하며(ProjectLock), 구성원과 역할은 잠근 뒤에 확인한다. 그래서 확인한 것은 저장할 때까지 그대로다.
/// 임명과 배정은 멱등이다: 이미 그렇게 되어 있으면 바꾸지도 기록하지도 않는다.
/// 권한이 생기고 없어지는 일은 어느 경로로 일어나든 같은 사건으로 남긴다 (시스템 역할과 같다). project_role.assigned/unassigned와
/// project.admin_appointed/dismissed만 골라 봐도 빠지지 않게, 구성원 넣기와 빼기도 역할마다, 프로젝트 관리자 여부마다 그 사건을 남긴다
/// (cause added, removed, left). 구성원 태그는 표시용이라 빠질 때 그 수만 남긴다.
/// </summary>
public sealed class ProjectMemberService(RanaDbContext db, PermissionService permissions, AuditWriter audit, TaskAssignments assignments, TimeProvider time)
{
    /// <summary>아이디 순이다.</summary>
    public async Task<ServiceResult<List<MemberRow>>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanRead() is { } problem)
        {
            return problem;
        }

        return await RowsAsync(projectId, gate.Project!.OwnerId, null, cancellationToken);
    }

    /// <summary>
    /// 구성원을 바로 넣는다 (초대와 수락 없음). 살아 있는 사람만 넣고, 이미 구성원이면 409 project_member_exists다.
    /// 구성원, 역할 배정, 기록(member_added, 역할마다 project_role.assigned, 프로젝트 관리자면 admin_appointed)을 함께 저장한다.
    /// </summary>
    public async Task<ServiceResult<MemberRow>> AddAsync(Guid projectId, AddMemberCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        return await db.WithProjectLockAsync<MemberRow>(projectId, async () =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == command.UserId && u.DeletedAt == null && u.Type == UserType.Human, cancellationToken))
            {
                return ServiceError.NotFound("user_not_found");
            }

            if (await db.ProjectMembers.AnyAsync(m => m.ProjectId == projectId && m.UserId == command.UserId, cancellationToken))
            {
                return ServiceError.Conflict("project_member_exists");
            }

            var wanted = (command.RoleIds ?? []).Distinct().ToList();
            var roles = await db.ProjectRoles.AsNoTracking()
                .Where(r => r.ProjectId == projectId && wanted.Contains(r.Id))
                .OrderBy(r => r.NormalizedName)
                .Select(r => new RoleSummary(r.Id, r.Name))
                .ToListAsync(cancellationToken);
            if (wanted.Where(id => roles.All(r => r.Id != id)).Select(id => (Guid?)id).FirstOrDefault() is { } unknown)
            {
                return ServiceError.BadRequest("role_unknown", new Dictionary<string, object> { ["roleId"] = unknown });
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            db.ProjectMembers.Add(new ProjectMember
            {
                ProjectId = projectId,
                UserId = command.UserId,
                IsProjectAdmin = command.IsProjectAdmin,
                JoinedAt = time.GetUtcNow().UtcDateTime,
            });
            db.ProjectMemberRoles.AddRange(roles.Select(r => new ProjectMemberRole { ProjectId = projectId, UserId = command.UserId, RoleId = r.Id }));
            audit.Add(new AuditEntry(AuditEvents.ProjectMemberAdded, AuditTargets.User, command.UserId, new { key }, ProjectId: projectId));
            foreach (var role in roles)
            {
                audit.Add(Assigned(projectId, key, command.UserId, role, "added"));
            }

            if (command.IsProjectAdmin)
            {
                audit.Add(AdminAppointed(projectId, key, command.UserId, "added"));
            }

            await db.SaveChangesAsync(cancellationToken);
            // 잠금을 풀기 전에 읽는다. 푼 뒤에 읽으면 그사이 빠진 사람일 수 있다.
            return (await RowsAsync(projectId, gate.Project!.OwnerId, command.UserId, cancellationToken)).Single();
        }, cancellationToken);
    }

    /// <summary>
    /// 구성원을 뺀다. 본인은 스스로 나갈 수 있고(cause left), 다른 사람은 프로젝트를 관리하는 사람만 뺀다(cause removed).
    /// 소유자는 빠질 수 없다 (소유권을 먼저 넘긴다). 역할 배정과 구성원 태그는 함께 지워지고(FK cascade), 잃는 역할마다 project_role.unassigned,
    /// 프로젝트 관리자였으면 admin_dismissed를 남긴다. 태그는 그 수만 member_removed에 남긴다.
    /// 맡은 작업은 모두 미할당으로 바꾸고 작업마다 이력을 남긴다 (cause member_removed, member_left).
    /// 남길 것을 읽은 뒤 배정이 더해지면 기록에서 빠지고, 작업이 맡겨지면 담당자가 남는다. 배정과 작업 쓰기도 같은 잠금을 거치므로 그럴 일이 없다.
    /// </summary>
    public async Task<ServiceError?> RemoveAsync(Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        var leaving = gate.User.Id == userId;
        if ((leaving ? gate.CanRead() : gate.CanManage()) is { } denied)
        {
            return denied;
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.Key, p.OwnerId }).SingleAsync(cancellationToken);
            if (project.OwnerId == userId)
            {
                return ServiceError.Conflict("project_owner_cannot_leave");
            }

            var member = await db.ProjectMembers.AsNoTracking().SingleOrDefaultAsync(m => m.ProjectId == projectId && m.UserId == userId, cancellationToken);
            if (member is null)
            {
                return ServiceError.NotFound("project_member_not_found");
            }

            var roles = (await db.RolesByMemberAsync(projectId, userId, cancellationToken))[userId].ToList();
            var tags = await db.ProjectMemberTagAssignments.CountAsync(a => a.ProjectId == projectId && a.UserId == userId, cancellationToken);
            await assignments.UnassignAllAsync(projectId, userId, leaving ? TaskHistoryCauses.MemberLeft : TaskHistoryCauses.MemberRemoved, cancellationToken);
            var deleted = await db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            if (deleted == 0)
            {
                return ServiceError.NotFound("project_member_not_found");
            }

            var cause = leaving ? "left" : "removed";
            audit.Add(new AuditEntry(AuditEvents.ProjectMemberRemoved, AuditTargets.User, userId, new { key = project.Key, tags, cause }, ProjectId: projectId));
            foreach (var role in roles)
            {
                audit.Add(Unassigned(projectId, project.Key, userId, role, cause));
            }

            if (member.IsProjectAdmin)
            {
                audit.Add(AdminDismissed(projectId, project.Key, userId, cause));
            }

            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>
    /// 프로젝트 관리자로 임명하거나 해제한다. 소유자는 늘 프로젝트 관리자라 해제할 수 없다 (409 project_owner_always_admin. 임명은 할 것이 없다).
    /// 바꾸는 문장은 지금 값과 다를 때만 바꾸므로, 동시에 같은 것을 해도 기록은 하나다.
    /// </summary>
    public async Task<ServiceError?> SetProjectAdminAsync(Guid projectId, Guid userId, bool isProjectAdmin, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var ownerId = await db.Projects.Where(p => p.Id == projectId).Select(p => p.OwnerId).SingleAsync(cancellationToken);
            if (ownerId == userId)
            {
                return isProjectAdmin ? false : ServiceError.Conflict("project_owner_always_admin");
            }

            if (await db.MemberProblemAsync(projectId, userId, alive: isProjectAdmin, cancellationToken) is { } problem)
            {
                return problem;
            }

            var changed = await db.ProjectMembers
                .Where(m => m.ProjectId == projectId && m.UserId == userId && m.IsProjectAdmin != isProjectAdmin)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsProjectAdmin, isProjectAdmin), cancellationToken);
            if (changed == 0)
            {
                return false;
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            await audit.WriteAsync(
                isProjectAdmin ? AdminAppointed(projectId, key, userId, "appointed") : AdminDismissed(projectId, key, userId, "dismissed"),
                cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>
    /// 구성원에게 그 프로젝트의 역할을 배정한다. 살아 있는 구성원에게만 한다.
    /// 이미 배정되어 있으면 아무것도 하지 않고, 없는 역할이면 404 role_not_found다.
    /// </summary>
    public Task<ServiceError?> AssignRoleAsync(Guid projectId, Guid userId, Guid roleId, CancellationToken cancellationToken) =>
        ChangeRoleAsync(projectId, userId, roleId, assign: true, cancellationToken);

    /// <summary>배정을 뺀다. 배정이 없으면 아무것도 하지 않는다. 삭제된 사용자의 배정도 뺄 수 있다.</summary>
    public Task<ServiceError?> UnassignRoleAsync(Guid projectId, Guid userId, Guid roleId, CancellationToken cancellationToken) =>
        ChangeRoleAsync(projectId, userId, roleId, assign: false, cancellationToken);

    private async Task<ServiceError?> ChangeRoleAsync(Guid projectId, Guid userId, Guid roleId, bool assign, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            if (await db.MemberProblemAsync(projectId, userId, alive: assign, cancellationToken) is { } problem)
            {
                return problem;
            }

            var role = await db.ProjectRoles
                .Where(r => r.ProjectId == projectId && r.Id == roleId)
                .Select(r => new RoleSummary(r.Id, r.Name))
                .SingleOrDefaultAsync(cancellationToken);
            if (role is null)
            {
                return ServiceError.NotFound("role_not_found");
            }

            var existing = await db.ProjectMemberRoles.SingleOrDefaultAsync(mr => mr.ProjectId == projectId && mr.UserId == userId && mr.RoleId == roleId, cancellationToken);
            if (existing is not null == assign)
            {
                return false;
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            if (assign)
            {
                db.ProjectMemberRoles.Add(new ProjectMemberRole { ProjectId = projectId, UserId = userId, RoleId = roleId });
                audit.Add(Assigned(projectId, key, userId, role, "assigned"));
            }
            else
            {
                db.ProjectMemberRoles.Remove(existing!);
                audit.Add(Unassigned(projectId, key, userId, role, "unassigned"));
            }

            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>project_role.assigned 기록. 대상은 사용자이고, 역할은 그때의 이름과 함께 남긴다.</summary>
    public static AuditEntry Assigned(Guid projectId, string? key, Guid userId, RoleSummary role, string cause) =>
        new(AuditEvents.ProjectRoleAssigned, AuditTargets.User, userId, new { key, roleId = role.Id, roleName = role.Name, cause }, ProjectId: projectId);

    /// <summary>project_role.unassigned 기록. 대상은 사용자이고, 역할은 그때의 이름과 함께 남긴다.</summary>
    public static AuditEntry Unassigned(Guid projectId, string? key, Guid userId, RoleSummary role, string cause) =>
        new(AuditEvents.ProjectRoleUnassigned, AuditTargets.User, userId, new { key, roleId = role.Id, roleName = role.Name, cause }, ProjectId: projectId);

    /// <summary>project.admin_appointed 기록. 대상은 사용자다. cause는 appointed, added(넣을 때), owner_changed(소유권을 넘긴 전 소유자)다.</summary>
    public static AuditEntry AdminAppointed(Guid projectId, string? key, Guid userId, string cause) =>
        new(AuditEvents.ProjectAdminAppointed, AuditTargets.User, userId, new { key, cause }, ProjectId: projectId);

    /// <summary>project.admin_dismissed 기록. 대상은 사용자다. cause는 dismissed, removed(뺄 때), left(스스로 나갈 때)다.</summary>
    public static AuditEntry AdminDismissed(Guid projectId, string? key, Guid userId, string cause) =>
        new(AuditEvents.ProjectAdminDismissed, AuditTargets.User, userId, new { key, cause }, ProjectId: projectId);

    /// <summary>구성원 행에 사용자, 역할, 태그를 붙인다. userId를 주면 그 사람만 읽는다.</summary>
    private async Task<List<MemberRow>> RowsAsync(Guid projectId, Guid ownerId, Guid? userId, CancellationToken cancellationToken)
    {
        var members = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && (userId == null || m.UserId == userId))
            .Join(db.Users.AsNoTracking(), m => m.UserId, u => u.Id, (m, u) => new { Member = m, User = u })
            .OrderBy(x => x.User.NormalizedUsername)
            .ToListAsync(cancellationToken);
        var roles = await db.RolesByMemberAsync(projectId, userId, cancellationToken);
        var tags = await db.TagsByMemberAsync(projectId, userId, cancellationToken);
        return
        [
            .. members.Select(x => new MemberRow(
                x.User,
                x.User.Id == ownerId,
                x.Member.IsProjectAdmin,
                [.. roles[x.User.Id]],
                [.. tags[x.User.Id]],
                x.Member.JoinedAt)),
        ];
    }
}
