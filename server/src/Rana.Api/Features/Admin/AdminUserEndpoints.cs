using Rana.Api.Auth;
using Rana.Api.Features.Profiles;
using Rana.Api.Localization;
using Rana.Core.Entities;

namespace Rana.Api.Features.Admin;

/// <summary>HTTP 요청을 받아 UserAdminService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class AdminUserEndpoints
{
    public static RouteGroupBuilder MapAdminUserEndpoints(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/admin/users")
            .WithTags("Admin")
            .RequireAuthorization(Policies.Admin)
            .RequireCsrf()
            .RequirePasswordChanged();

        users.MapGet("", async (string? search, bool? includeDeleted, int? limit, int? offset, UserAdminService service, Localizer localizer, TimeProvider time, CancellationToken ct) =>
        {
            var query = new UserQuery(search, includeDeleted ?? false, limit ?? UserQuery.DefaultLimit, offset ?? 0);
            if (query is not { Limit: >= 1 and <= UserQuery.MaxLimit, Offset: >= 0 })
            {
                return ApiProblems.From(ServiceError.BadRequest("invalid_request"), localizer);
            }

            var page = await service.ListAsync(query, ct);
            var roles = await service.RolesOfAsync([.. page.Users.Select(u => u.Id)], ct);
            var now = time.GetUtcNow().UtcDateTime;
            return Results.Ok(new UserListResponse([.. page.Users.Select(u => AdminUserResponse.From(u, roles[u.Id], now))], page.Total));
        });

        users.MapGet("/{id:guid}", async (Guid id, UserAdminService service, Localizer localizer, TimeProvider time, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } user
                ? Results.Ok(await ResponseAsync(user, service, time, ct))
                : ApiProblems.From(ServiceError.NotFound("user_not_found"), localizer));

        users.MapPost("", async (CreateUserRequest request, UserAdminService service, Localizer localizer, TimeProvider time, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(
                new CreateUserCommand(request.Username, request.Password, request.Name, request.Email, request.Locale, request.TimeZone, request.IsAdmin, request.RoleIds),
                ct);
            if (result.Error is { } error)
            {
                return ApiProblems.From(error, localizer);
            }

            var created = result.Value!;
            return Results.Created(
                $"/api/v1/admin/users/{created.User.Id}",
                new CreateUserResponse(await ResponseAsync(created.User, service, time, ct), created.OneTimePassword, created.User.PasswordExpiresAt));
        });

        users.MapPatch("/{id:guid}", async (Guid id, UpdateUserRequest request, UserAdminService service, Localizer localizer, TimeProvider time, CancellationToken ct) =>
        {
            var profile = new ProfileChanges(request.Name, request.Email, request.Locale, request.TimeZone);
            var result = await service.UpdateAsync(id, new UpdateUserCommand(profile, request.IsAdmin), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(await ResponseAsync(result.Value!, service, time, ct));
        });

        users.MapDelete("/{id:guid}", async (Guid id, UserAdminService service, CurrentUser current, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.DeleteAsync(current.Id!.Value, id, ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.NoContent();
        });

        users.MapPost("/{id:guid}/restore", async (Guid id, UserAdminService service, Localizer localizer, TimeProvider time, CancellationToken ct) =>
        {
            var result = await service.RestoreAsync(id, ct);
            if (result.Error is { } error)
            {
                return ApiProblems.From(error, localizer);
            }

            var restored = result.Value!;
            return Results.Ok(new RestoredUserResponse(await ResponseAsync(restored.User, service, time, ct), restored.OneTimePassword, restored.ExpiresAt));
        });

        users.MapPost("/{id:guid}/one-time-password", async (Guid id, UserAdminService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.IssueOneTimePasswordAsync(id, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new OneTimePasswordResponse(result.Value!.OneTimePassword, result.Value.ExpiresAt));
        });

        users.MapPost("/{id:guid}/unlock", async (Guid id, UserAdminService service, Localizer localizer, CancellationToken ct) =>
            await service.UnlockAsync(id, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        return api;
    }

    private static async Task<AdminUserResponse> ResponseAsync(User user, UserAdminService service, TimeProvider time, CancellationToken ct)
    {
        var roles = await service.RolesOfAsync([user.Id], ct);
        return AdminUserResponse.From(user, roles[user.Id], time.GetUtcNow().UtcDateTime);
    }
}
