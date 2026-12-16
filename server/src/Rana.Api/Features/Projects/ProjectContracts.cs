using System.Text.Json;
using Rana.Api.Features.Users;
using Rana.Api.Json;
using Rana.Core.Permissions;

namespace Rana.Api.Features.Projects;

/// <summary>
/// 프로젝트 만들기. 키는 ASCII 문자로 시작하는 ASCII 문자와 숫자 2~32자이고, 소문자로 보내도 대문자로 바꿔 받는다 (휴지통에 있는 것과도 겹칠 수 없다).
/// 이름은 1~256자, 설명은 1024자까지다 (앞뒤 공백 제외).
/// </summary>
public sealed record CreateProjectRequest(string Key, string Name, string? Description = null);

/// <summary>
/// 프로젝트 고치기. 보낸 필드만 바꾸고, 설명에 null을 보내면 지운다. 이름에 null은 400이다.
/// init 속성으로 두는 까닭은 UpdateUserRequest와 같다.
/// </summary>
public sealed record UpdateProjectRequest
{
    public Optional<string?> Name { get; init; }
    public Optional<string?> Description { get; init; }

    /// <summary>받지 않는다. 보내면 400 project_key_not_editable이다 (1단계에서는 키를 바꿀 수 없다).</summary>
    public Optional<JsonElement> Key { get; init; }
}

/// <summary>소유권을 받을 사람. 그 프로젝트의 살아 있는 구성원이어야 한다.</summary>
public sealed record TransferOwnerRequest(Guid UserId);

/// <summary>목록의 프로젝트 하나. DeletedAt이 있으면 휴지통에 있다.</summary>
public sealed record ProjectResponse(
    Guid Id,
    string Key,
    string Name,
    string? Description,
    UserSummary Owner,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? DeletedAt)
{
    public static ProjectResponse From(ProjectRow row) => new(
        row.Project.Id,
        row.Project.Key,
        row.Project.Name,
        row.Project.Description,
        UserSummary.From(row.Owner),
        row.Project.CreatedAt,
        row.Project.UpdatedAt,
        row.Project.DeletedAt);
}

/// <summary>
/// 요청한 사람의 그 프로젝트 안 자리. CanManage는 관리자, 소유자, 프로젝트 관리자다 (구성원과 역할 관리, 휴지통).
/// Actions는 지금 할 수 있는 프로젝트 동작의 키다 (휴지통에 있으면 비었다).
/// </summary>
public sealed record ProjectMeResponse(bool IsOwner, bool CanManage, IReadOnlyList<string> Actions);

public sealed record ProjectDetailResponse(
    Guid Id,
    string Key,
    string Name,
    string? Description,
    UserSummary Owner,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? DeletedAt,
    ProjectMeResponse Me)
{
    public static ProjectDetailResponse From(ProjectView view) => new(
        view.Project.Id,
        view.Project.Key,
        view.Project.Name,
        view.Project.Description,
        UserSummary.From(view.Owner),
        view.Project.CreatedAt,
        view.Project.UpdatedAt,
        view.Project.DeletedAt,
        new ProjectMeResponse(
            view.Gate.IsOwner,
            view.Gate.Manages,
            [.. ProjectActions.All.Where(a => view.Gate.Judge(a) == ProjectAccess.Allowed).Select(a => a.Key)]));
}

public sealed record ProjectListResponse(IReadOnlyList<ProjectResponse> Projects);

public sealed record AdminProjectListResponse(IReadOnlyList<ProjectResponse> Projects, int Total);
