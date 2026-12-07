using Rana.Core.Entities;

namespace Rana.Api.Features.Auth;

public sealed record LoginRequest(string Username, string Password, ClientKind Client = ClientKind.Web, string? ClientName = null);

/// <summary>웹은 쿠키로 로그인되므로 Tokens가 비어 있다. 데스크톱과 앱은 Tokens를 받는다.</summary>
public sealed record LoginResponse(UserResponse User, TokenPair? Tokens);

public sealed record RefreshRequest(string RefreshToken);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record CsrfResponse(string Token);

public sealed record UserResponse(
    Guid Id,
    string Username,
    string? Name,
    string? Email,
    bool IsAdmin,
    bool MustChangePassword,
    string? Locale,
    string? TimeZone)
{
    public static UserResponse From(User user) => new(
        user.Id, user.Username, user.Name, user.Email, user.IsAdmin, user.MustChangePassword, user.Locale, user.TimeZone);
}
