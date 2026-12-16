using Rana.Api.Json;
using Rana.Core.Entities;

namespace Rana.Api.Features.ProjectRoles;

// 요청은 시스템 역할의 것(Roles.CreateRoleRequest, Roles.UpdateRoleRequest)과 모양이 같지만, 기본 역할 여부가 없어 따로 둔다.

/// <summary>
/// 프로젝트 역할 만들기. 이름은 1~64자(앞뒤 공백 제외, 그 프로젝트 안에서 중복 불가), 설명은 1024자까지다.
/// 동작은 프로젝트 동작의 키이고, 생략하면 빈 목록이다 (null은 400).
/// </summary>
public sealed record CreateProjectRoleRequest
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public string[] Actions { get; init; } = [];
}

/// <summary>프로젝트 역할 고치기. 보낸 필드만 바꾸고, 동작은 보내면 통째로 바꾼다. Version은 고치기 전에 읽은 값이고 반드시 보낸다.</summary>
public sealed record UpdateProjectRoleRequest
{
    public required int Version { get; init; }
    public Optional<string?> Name { get; init; }
    public Optional<string?> Description { get; init; }
    public Optional<string?[]?> Actions { get; init; }
}

public sealed record ProjectRoleResponse(
    Guid Id,
    string Name,
    string? Description,
    IReadOnlyList<string> Actions,
    int Version,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public static ProjectRoleResponse From(ProjectRole role) =>
        new(role.Id, role.Name, role.Description, role.Actions, role.Version, role.CreatedAt, role.UpdatedAt);
}

public sealed record ProjectRoleListResponse(IReadOnlyList<ProjectRoleResponse> Roles);
