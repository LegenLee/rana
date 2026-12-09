using Rana.Api.Features.Roles;
using Rana.Api.Json;
using Rana.Core.Entities;

namespace Rana.Api.Features.Admin;

/// <summary>RoleIds는 배정할 시스템 역할이다. 생략하면 기본 역할, 빈 목록이면 아무것도 배정하지 않는다.</summary>
public sealed record CreateUserRequest(
    string Username,
    string? Password = null,
    string? Name = null,
    string? Email = null,
    string? Locale = null,
    string? TimeZone = null,
    bool IsAdmin = false,
    Guid[]? RoleIds = null);

/// <summary>
/// 관리자의 사용자 수정. 보낸 필드만 바꾸고, null은 지운다 (JSON Merge Patch). 아이디는 바꿀 수 없다.
/// 생성자 매개변수가 아니라 init 속성으로 둔다: 빠진 필드가 "보내지 않음"이 되고, OpenAPI 문서가 기본값을 직렬화하려다 실패하지 않는다.
/// </summary>
public sealed record UpdateUserRequest
{
    public Optional<string?> Name { get; init; }
    public Optional<string?> Email { get; init; }
    public Optional<string?> Locale { get; init; }
    public Optional<string?> TimeZone { get; init; }
    public Optional<bool> IsAdmin { get; init; }
}

/// <summary>
/// 관리자가 보는 사용자. 비밀번호 해시, securityStamp, 실패 횟수 같은 내부 값은 싣지 않는다.
/// LockedUntil은 지금 잠겨 있을 때만 잠금이 끝나는 시각이다. Roles는 배정된 시스템 역할이다 (삭제된 사용자도 복구하면 돌아올 배정을 보인다).
/// </summary>
public sealed record AdminUserResponse(
    Guid Id,
    string Username,
    string? Name,
    string? Email,
    string? Locale,
    string? TimeZone,
    bool IsAdmin,
    IReadOnlyList<RoleSummary> Roles,
    bool MustChangePassword,
    DateTime? LockedUntil,
    DateTime CreatedAt,
    DateTime? DeletedAt)
{
    public static AdminUserResponse From(User user, IReadOnlyList<RoleSummary> roles, DateTime now) => new(
        user.Id,
        user.Username,
        user.Name,
        user.Email,
        user.Locale,
        user.TimeZone,
        user.IsAdmin,
        roles,
        user.MustChangePassword,
        user.LockoutEnd > now ? user.LockoutEnd : null,
        user.CreatedAt,
        user.DeletedAt);
}

public sealed record UserListResponse(IReadOnlyList<AdminUserResponse> Users, int Total);

/// <summary>OneTimePassword는 이 응답에서 한 번만 보인다. 관리자가 보고 사용자에게 전해 준다.</summary>
public sealed record CreateUserResponse(AdminUserResponse User, string? OneTimePassword, DateTime? OneTimePasswordExpiresAt);

public sealed record OneTimePasswordResponse(string OneTimePassword, DateTime ExpiresAt);

/// <summary>복구하면 새 일회용 비밀번호를 발급한다. 이 응답에서 한 번만 보인다.</summary>
public sealed record RestoredUserResponse(AdminUserResponse User, string OneTimePassword, DateTime OneTimePasswordExpiresAt);
