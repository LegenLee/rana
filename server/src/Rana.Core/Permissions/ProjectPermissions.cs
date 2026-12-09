namespace Rana.Core.Permissions;

/// <summary>프로젝트 동작 판단의 결과.</summary>
public enum ProjectAccess
{
    /// <summary>구성원이 아니다. 프로젝트가 있다는 것도 드러내지 않는다 (404 project_not_found).</summary>
    None,

    /// <summary>프로젝트는 보이지만 그 동작은 할 수 없다 (403 permission_denied).</summary>
    Denied,

    Allowed,
}

/// <summary>판단할 사용자. DeletedAt이 있으면 IsDeleted.</summary>
public sealed record PermissionUser(Guid Id, bool IsAdmin, bool IsDeleted);

/// <summary>판단할 프로젝트. 휴지통에 있으면 InTrash.</summary>
public sealed record PermissionProject(Guid Id, Guid OwnerId, bool InTrash);

/// <summary>구성원 행과 그 사람에게 배정된 프로젝트 역할. 구성원이 아니면 넘기지 않는다 (null).</summary>
public sealed record PermissionMember(bool IsProjectAdmin, IReadOnlyList<ProjectRoleGrant> Roles);

/// <summary>배정된 프로젝트 역할 하나. ProjectId는 그 역할이 속한 프로젝트다.</summary>
public sealed record ProjectRoleGrant(Guid ProjectId, IReadOnlyList<string> Actions);

/// <summary>
/// 프로젝트 동작 판단. DB를 모르는 순수 함수라 메모리 데이터로 시험한다. 규칙은 기획 문서의 역할 결정(2026-12-08)을 따른다.
/// <list type="bullet">
/// <item>관리자는 구성원이 아니어도 모든 동작을 가진다.</item>
/// <item>소유자는 구성원 행과 상관없이 늘 구성원이자 프로젝트 관리자다. 프로젝트 관리자는 그 프로젝트의 모든 동작을 가진다.</item>
/// <item>일반 구성원은 그 프로젝트의 역할에 든 동작만 가진다. 다른 프로젝트의 역할은 데이터가 가리켜도 보지 않는다.</item>
/// <item>휴지통의 프로젝트에는 누구도 동작이 없다. 복원할 수 있는 사람(관리자와 프로젝트 관리자)에게는 거부, 그 밖에는 없음이다.</item>
/// <item>삭제된 사용자는 소유자라도 아무것도 없다.</item>
/// </list>
/// </summary>
public static class ProjectPermissions
{
    public static ProjectAccess Judge(PermissionUser user, PermissionProject? project, PermissionMember? member, ProjectAction action)
    {
        if (user.IsDeleted || project is null)
        {
            return ProjectAccess.None;
        }

        var managesProject = project.OwnerId == user.Id || member is { IsProjectAdmin: true };
        if (project.InTrash)
        {
            return user.IsAdmin || managesProject ? ProjectAccess.Denied : ProjectAccess.None;
        }

        if (user.IsAdmin || managesProject)
        {
            return ProjectAccess.Allowed;
        }

        if (member is null)
        {
            return ProjectAccess.None;
        }

        return member.Roles.Any(role => role.ProjectId == project.Id && role.Actions.Contains(action.Key))
            ? ProjectAccess.Allowed
            : ProjectAccess.Denied;
    }
}
