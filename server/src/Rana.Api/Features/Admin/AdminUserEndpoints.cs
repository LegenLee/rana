using Rana.Api.Auth;
using Rana.Api.Features.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.Admin;

public sealed record CreateUserRequest(
    string Username,
    string? Password = null,
    string? Name = null,
    string? Email = null,
    string? Locale = null,
    string? TimeZone = null,
    bool IsAdmin = false);

/// <summary>OneTimePassword는 이 응답에서 한 번만 보인다. 관리자가 보고 사용자에게 전해 준다.</summary>
public sealed record CreateUserResponse(UserResponse User, string? OneTimePassword, DateTime? OneTimePasswordExpiresAt);

public sealed record OneTimePasswordResponse(string OneTimePassword, DateTime ExpiresAt);

/// <summary>HTTP 요청을 받아 UserAdminService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class AdminUserEndpoints
{
    public static RouteGroupBuilder MapAdminUserEndpoints(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/admin/users")
            .WithTags("Admin")
            .RequireAuthorization(Policies.Admin)
            .AddEndpointFilter<CsrfFilter>()
            .AddEndpointFilter<PasswordChangeRequiredFilter>();

        users.MapPost("", async (CreateUserRequest request, UserAdminService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(
                new CreateUserCommand(request.Username, request.Password, request.Name, request.Email, request.Locale, request.TimeZone, request.IsAdmin),
                ct);
            if (result.Error is { } error)
            {
                return ApiProblems.From(error, localizer);
            }

            var created = result.Value!;
            return Results.Created(
                $"/api/v1/admin/users/{created.User.Id}",
                new CreateUserResponse(UserResponse.From(created.User), created.OneTimePassword, created.User.PasswordExpiresAt));
        });

        users.MapPost("/{id:guid}/one-time-password", async (Guid id, UserAdminService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.IssueOneTimePasswordAsync(id, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new OneTimePasswordResponse(result.Value.OneTimePassword, result.Value.ExpiresAt));
        });

        return api;
    }
}
