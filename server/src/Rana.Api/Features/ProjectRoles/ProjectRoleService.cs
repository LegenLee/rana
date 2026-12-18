using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.ProjectMembers;
using Rana.Api.Features.Projects;
using Rana.Api.Features.Roles;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Data;

namespace Rana.Api.Features.ProjectRoles;

// 2026-12-16 바꾸는 일을 모두 프로젝트 잠금으로 묶음 (ProjectMemberService와 같은 까닭).
/// <summary>
/// 프로젝트 역할 관리. 권한을 바꾸는 일이라 동작으로 열지 않고 프로젝트를 관리하는 사람(관리자, 소유자, 프로젝트 관리자)만 한다.
/// 읽기는 구성원 누구나 한다. 입력 검사와 오류 코드는 시스템 역할과 같다 (RoleRules). HTTP는 모른다.
/// 바꾸는 일은 모두 프로젝트를 잠그고 하므로(ProjectLock), 읽은 이름과 동작은 저장할 때까지 그대로다. 유니크 인덱스와 버전 칼럼은 마지막 방어다.
/// </summary>
public sealed class ProjectRoleService(RanaDbContext db, PermissionService permissions, AuditWriter audit)
{
    /// <summary>이름 순이다.</summary>
    public async Task<ServiceResult<List<ProjectRole>>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanRead() is { } problem)
        {
            return problem;
        }

        return await db.ProjectRoles.AsNoTracking().Where(r => r.ProjectId == projectId).OrderBy(r => r.NormalizedName).ToListAsync(cancellationToken);
    }

    public async Task<ServiceResult<ProjectRole>> GetAsync(Guid projectId, Guid roleId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanRead() is { } problem)
        {
            return problem;
        }

        var role = await db.ProjectRoles.AsNoTracking().SingleOrDefaultAsync(r => r.ProjectId == projectId && r.Id == roleId, cancellationToken);
        return role is null ? ServiceError.NotFound("role_not_found") : role;
    }

    public async Task<ServiceResult<ProjectRole>> CreateAsync(Guid projectId, CreateRoleCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var (name, description, actions) = (RoleRules.Name(command.Name), RoleRules.Description(command.Description), RoleRules.Actions(command.Actions, ActionScope.Project));
        if ((name.Error ?? description.Error ?? actions.Error) is { } problem)
        {
            return problem;
        }

        return await db.WithProjectLockAsync<ProjectRole>(projectId, async () =>
        {
            var normalizedName = RoleName.Normalize(name.Value!);
            if (await db.ProjectRoles.AnyAsync(r => r.ProjectId == projectId && r.NormalizedName == normalizedName, cancellationToken))
            {
                return ServiceError.Conflict("role_name_taken");
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            var role = new ProjectRole { ProjectId = projectId, Name = name.Value!, NormalizedName = normalizedName, Description = description.Value, Actions = actions.Value! };
            db.ProjectRoles.Add(role);
            audit.Add(new AuditEntry(AuditEvents.ProjectRoleCreated, AuditTargets.ProjectRole, role.Id, new { key, name = role.Name, actions = role.Actions }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return role;
        }, cancellationToken);
    }

    /// <summary>
    /// 이름, 설명, 동작을 바꾼다. 확인과 저장은 시스템 역할과 같다 (RoleService.UpdateAsync): 읽은 뒤 다른 곳에서 고쳤으면 409 role_changed이고,
    /// 바뀐 것이 없으면 저장하지도 기록하지도 않는다.
    /// </summary>
    public async Task<ServiceResult<ProjectRole>> UpdateAsync(Guid projectId, Guid roleId, UpdateRoleCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        return await db.WithProjectLockAsync<ProjectRole>(projectId, async () =>
        {
            var role = await db.ProjectRoles.SingleOrDefaultAsync(r => r.ProjectId == projectId && r.Id == roleId, cancellationToken);
            if (role is null)
            {
                return ServiceError.NotFound("role_not_found");
            }

            if (role.Version != command.Version)
            {
                return ServiceError.Conflict("role_changed");
            }

            var name = command.Name.HasValue ? RoleRules.Name(command.Name.Value) : role.Name;
            var description = command.Description.HasValue ? RoleRules.Description(command.Description.Value) : role.Description;
            var actions = command.Actions.HasValue ? RoleRules.Actions(command.Actions.Value, ActionScope.Project) : role.Actions;
            if ((name.Error ?? description.Error ?? actions.Error) is { } problem)
            {
                return problem;
            }

            var normalizedName = RoleName.Normalize(name.Value!);
            if (normalizedName != role.NormalizedName
                && await db.ProjectRoles.AnyAsync(r => r.ProjectId == projectId && r.NormalizedName == normalizedName && r.Id != roleId, cancellationToken))
            {
                return ServiceError.Conflict("role_name_taken");
            }

            var changes = new Dictionary<string, object>();
            if (name.Value != role.Name)
            {
                changes["name"] = new { before = role.Name, after = name.Value };
            }

            if (!actions.Value!.SequenceEqual(role.Actions))
            {
                changes["actions"] = new { before = role.Actions, after = actions.Value };
            }

            if (description.Value != role.Description)
            {
                changes["description"] = new { before = role.Description, after = description.Value };
            }

            if (changes.Count == 0)
            {
                return role;
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            role.Name = name.Value!;
            role.NormalizedName = normalizedName;
            role.Description = description.Value;
            role.Actions = actions.Value!;
            audit.Add(new AuditEntry(AuditEvents.ProjectRoleUpdated, AuditTargets.ProjectRole, role.Id, new { key, name = role.Name, changes }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return role;
        }, cancellationToken);
    }

    /// <summary>
    /// 역할을 지운다. 배정도 함께 지워지고(FK cascade), 잃는 사람마다 project_role.unassigned(cause role_deleted)를 남긴다.
    /// 삭제된 사용자도 구성원 행과 배정이 남아 있으므로(복구하면 돌아온다) 함께 남긴다.
    /// 잃는 사람을 읽은 뒤 배정이 더해지면 기록에서 빠지고, 역할을 읽은 뒤 이름이 바뀌면 옛 이름으로 남는다. 둘 다 같은 잠금을 거치므로 그럴 일이 없다.
    /// </summary>
    public async Task<ServiceError?> DeleteAsync(Guid projectId, Guid roleId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var role = await db.ProjectRoles.AsNoTracking().SingleOrDefaultAsync(r => r.ProjectId == projectId && r.Id == roleId, cancellationToken);
            if (role is null)
            {
                return ServiceError.NotFound("role_not_found");
            }

            var holders = await db.ProjectMemberRoles
                .Where(mr => mr.ProjectId == projectId && mr.RoleId == roleId)
                .Select(mr => mr.UserId)
                .ToListAsync(cancellationToken);
            var deleted = await db.ProjectRoles.Where(r => r.ProjectId == projectId && r.Id == roleId).ExecuteDeleteAsync(cancellationToken);
            if (deleted == 0)
            {
                return ServiceError.NotFound("role_not_found");
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            audit.Add(new AuditEntry(
                AuditEvents.ProjectRoleDeleted,
                AuditTargets.ProjectRole,
                roleId,
                new { key, name = role.Name, actions = role.Actions, unassignedFrom = holders.Count },
                ProjectId: projectId));
            foreach (var userId in holders)
            {
                audit.Add(ProjectMemberService.Unassigned(projectId, key, userId, new RoleSummary(role.Id, role.Name), "role_deleted"));
            }

            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }
}
