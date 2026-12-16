using Microsoft.EntityFrameworkCore;
using Rana.Core.Permissions;
using Rana.Data;

namespace Rana.Api.Auth;

/// <summary>
/// 요청한 사용자의 권한. 토큰에 넣지 않고 요청마다 DB에서 읽는다 (역할을 고치거나 빼면 다음 요청부터 반영된다).
/// 한 요청 안에서는 시스템 동작을 한 번만 읽는다.
/// </summary>
public sealed class PermissionService(RanaDbContext db, CurrentUser currentUser)
{
    private IReadOnlySet<string>? _systemActions;

    /// <summary>
    /// 배정된 시스템 역할로 받은 시스템 동작의 합집합. 관리자 여부는 따지지 않는다.
    /// 모르는 키와 다른 스코프의 키(DB에 직접 넣은 것 등)는 뺀다.
    /// </summary>
    public async Task<IReadOnlySet<string>> SystemActionsAsync(CancellationToken cancellationToken)
    {
        if (_systemActions is null)
        {
            var user = await currentUser.GetAsync(cancellationToken);
            var granted = user is null
                ? []
                : await db.UserRoles
                    .Where(ur => ur.UserId == user.Id)
                    .Join(db.SystemRoles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Actions)
                    .ToListAsync(cancellationToken);
            _systemActions = granted
                .SelectMany(actions => actions)
                .Where(key => SystemActions.Find(key) is not null)
                .ToHashSet(StringComparer.Ordinal);
        }

        return _systemActions;
    }

    /// <summary>시스템 동작을 할 수 있는가. 관리자는 역할 없이도 모두 할 수 있다. 프로젝트 관리자나 소유자인 것은 상관없다.</summary>
    public async Task<bool> CanAsync(SystemAction action, CancellationToken cancellationToken) =>
        await currentUser.GetAsync(cancellationToken) is { } user
            && (user.IsAdmin || (await SystemActionsAsync(cancellationToken)).Contains(action.Key));

    /// <summary>
    /// 그 프로젝트에서 동작을 할 수 있는가 (ProjectPermissions.Judge). 없음(None)이면 프로젝트가 있다는 것도 드러내지 않는다 (404).
    /// </summary>
    public async Task<ProjectAccess> JudgeProjectAsync(Guid projectId, ProjectAction action, CancellationToken cancellationToken) =>
        (await ProjectAsync(projectId, cancellationToken)).Judge(action);

    // 2026-12-15 판단에 쓰는 데이터를 ProjectGate로 묶어, 프로젝트 API가 동작 판단 말고도 보이는지와 관리 여부를 함께 보게 함.
    /// <summary>
    /// 그 프로젝트에서 요청한 사용자의 자리 (프로젝트, 구성원 행, 배정된 프로젝트 역할). 추적하지 않고 읽는다.
    /// 배정은 역할의 id로만 잇고 프로젝트는 판단 함수가 맞춰 본다: 다른 프로젝트의 역할을 가리키는 데이터가 있어도 권한이 새지 않게.
    /// </summary>
    public async Task<ProjectGate> ProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        // 삭제된 사용자는 읽히지 않는다 (CurrentUser). 소유자였어도 아무것도 없다.
        if (await currentUser.GetAsync(cancellationToken) is not { } user)
        {
            return new ProjectGate(new PermissionUser(Guid.Empty, IsAdmin: false, IsDeleted: true), null, null);
        }

        var project = await db.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new PermissionProject(p.Id, p.OwnerId, p.DeletedAt != null))
            .SingleOrDefaultAsync(cancellationToken);
        var membership = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.UserId == user.Id)
            .Select(m => new { m.IsProjectAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        PermissionMember? member = null;
        if (membership is not null)
        {
            var roles = await db.ProjectMemberRoles.AsNoTracking()
                .Where(mr => mr.ProjectId == projectId && mr.UserId == user.Id)
                .Join(db.ProjectRoles, mr => mr.RoleId, r => r.Id, (mr, r) => new { r.ProjectId, r.Actions })
                .ToListAsync(cancellationToken);
            member = new PermissionMember(membership.IsProjectAdmin, [.. roles.Select(r => new ProjectRoleGrant(r.ProjectId, r.Actions))]);
        }

        return new ProjectGate(new PermissionUser(user.Id, user.IsAdmin, user.DeletedAt is not null), project, member);
    }
}
