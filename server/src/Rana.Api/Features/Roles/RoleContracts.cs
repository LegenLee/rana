using System.Text.Json;
using Rana.Api.Json;
using Rana.Core.Entities;

namespace Rana.Api.Features.Roles;

/// <summary>
/// 시스템 역할 만들기. 이름은 1~64자(앞뒤 공백 제외), 설명은 1024자까지다. 동작은 시스템 동작의 키이고, 생략하면 빈 목록이다 (null은 400).
/// 기본 역할 지정은 따로 한다 (POST /admin/roles/{id}/default).
/// </summary>
public sealed record CreateRoleRequest
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public string[] Actions { get; init; } = [];
}

/// <summary>
/// 시스템 역할 고치기. 보낸 필드만 바꾸고, 동작은 보내면 통째로 바꾼다. Version은 고치기 전에 읽은 값이고 반드시 보낸다.
/// init 속성으로 두는 까닭은 UpdateUserRequest와 같다.
/// </summary>
public sealed record UpdateRoleRequest
{
    public required int Version { get; init; }
    public Optional<string?> Name { get; init; }
    public Optional<string?> Description { get; init; }
    public Optional<string?[]?> Actions { get; init; }

    /// <summary>받지 않는다. 보내면 400 role_default_not_editable이다 (기본 역할은 POST /admin/roles/{id}/default로 바꾼다).</summary>
    public Optional<JsonElement> IsDefault { get; init; }
}

public sealed record RoleResponse(
    Guid Id,
    string Name,
    string? Description,
    IReadOnlyList<string> Actions,
    bool IsDefault,
    int Version,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public static RoleResponse From(SystemRole role) =>
        new(role.Id, role.Name, role.Description, role.Actions, role.IsDefault, role.Version, role.CreatedAt, role.UpdatedAt);
}

public sealed record RoleListResponse(IReadOnlyList<RoleResponse> Roles);
