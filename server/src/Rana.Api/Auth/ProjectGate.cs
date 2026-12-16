using Rana.Core.Permissions;

namespace Rana.Api.Auth;

/// <summary>
/// 한 프로젝트에서 요청한 사용자가 할 수 있는 일. PermissionService.ProjectAsync가 한 번 읽어 만든다.
/// 검사마다 막을 까닭이 있으면 그 오류를, 없으면 null을 돌려준다. 오류의 순서는 이렇다.
/// <list type="number">
/// <item>프로젝트가 있다는 것을 모르는 사람: 404 project_not_found (ProjectPermissions.Sees).</item>
/// <item>휴지통에 있는 프로젝트를 고치려 함: 409 project_in_trash (복원과 영구 삭제만 된다).</item>
/// <item>할 수 없는 일: 403 (동작이면 permission_denied, 관리면 project_admin_required).</item>
/// </list>
/// </summary>
public sealed record ProjectGate(PermissionUser User, PermissionProject? Project, PermissionMember? Member)
{
    private static readonly ServiceError NotFound = ServiceError.NotFound("project_not_found");
    private static readonly ServiceError InTrash = ServiceError.Conflict("project_in_trash");

    /// <summary>관리자, 소유자, 프로젝트 관리자 (ProjectPermissions.Manages).</summary>
    public bool Manages => ProjectPermissions.Manages(User, Project, Member);

    public bool IsOwner => !User.IsDeleted && Project is not null && Project.OwnerId == User.Id;

    public ProjectAccess Judge(ProjectAction action) => ProjectPermissions.Judge(User, Project, Member, action);

    /// <summary>프로젝트 자체를 읽는다. 휴지통에 있어도 관리하는 사람에게는 보인다.</summary>
    public ServiceError? CanSee() => ProjectPermissions.Sees(User, Project, Member) ? null : NotFound;

    /// <summary>휴지통 밖의 프로젝트에 든 것을 읽는다 (구성원, 역할, 구성원 태그).</summary>
    public ServiceError? CanRead() => CanSee() ?? (Project!.InTrash ? InTrash : null);

    /// <summary>프로젝트 동작을 한다 (ProjectPermissions.Judge).</summary>
    public ServiceError? CanDo(ProjectAction action) => Judge(action) switch
    {
        ProjectAccess.Allowed => null,
        ProjectAccess.Denied when Project!.InTrash => InTrash,
        ProjectAccess.Denied => ServiceError.Forbidden("permission_denied", new Dictionary<string, object> { ["action"] = action.Key }),
        _ => NotFound,
    };

    /// <summary>동작으로 열지 않은 관리 (휴지통으로 옮기기, 구성원과 역할 관리 등). 휴지통 밖에서만 된다.</summary>
    public ServiceError? CanManage() => CanRead() ?? (Manages ? null : ServiceError.Forbidden("project_admin_required"));

    /// <summary>휴지통에 있는 프로젝트를 복원하거나 영구 삭제한다.</summary>
    public ServiceError? CanManageTrash() =>
        CanSee() ?? (!Manages ? ServiceError.Forbidden("project_admin_required")
            : !Project!.InTrash ? ServiceError.Conflict("project_not_in_trash")
            : null);

    /// <summary>소유권을 넘긴다. 소유자와 관리자만 된다 (프로젝트 관리자는 안 된다).</summary>
    public ServiceError? CanTransfer() => CanRead() ?? (User.IsAdmin || IsOwner ? null : ServiceError.Forbidden("project_owner_required"));
}
