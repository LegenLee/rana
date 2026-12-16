using Rana.Api.Features.Projects;
using Rana.Api.Features.Roles;
using Rana.Api.Features.Users;

namespace Rana.Api.Features.ProjectMembers;

/// <summary>
/// 구성원 넣기. RoleIds는 그 프로젝트의 역할이고, 생략하면 역할 없이(읽기만) 넣는다. 없는 역할이 섞였으면 400 role_unknown이다.
/// </summary>
public sealed record AddMemberRequest(Guid UserId, Guid[]? RoleIds = null, bool IsProjectAdmin = false);

/// <summary>
/// 구성원 한 사람. 소유자는 IsProjectAdmin과 상관없이 프로젝트 관리자다 (IsProjectAdmin은 저장된 값 그대로다).
/// 삭제된 사용자도 구성원으로 남아 User.IsDeleted와 함께 보인다. Roles는 배정된 그 프로젝트의 역할, Tags는 붙은 구성원 태그다.
/// </summary>
public sealed record ProjectMemberResponse(
    UserSummary User,
    bool IsOwner,
    bool IsProjectAdmin,
    IReadOnlyList<RoleSummary> Roles,
    IReadOnlyList<MemberTagSummary> Tags,
    DateTime JoinedAt)
{
    public static ProjectMemberResponse From(MemberRow row) =>
        new(UserSummary.From(row.User), row.IsOwner, row.IsProjectAdmin, row.Roles, row.Tags, row.JoinedAt);
}

public sealed record ProjectMemberListResponse(IReadOnlyList<ProjectMemberResponse> Members);
