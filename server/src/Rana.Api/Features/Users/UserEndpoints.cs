using Rana.Api.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.Users;

/// <summary>로그인한 누구나 쓰는 사용자 찾기.</summary>
public static class UserEndpoints
{
    public static RouteGroupBuilder MapUserEndpoints(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users")
            .WithTags("Users")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        users.MapGet("", async (string? search, int? limit, UserDirectoryService service, Localizer localizer, CancellationToken ct) =>
        {
            var take = limit ?? UserDirectoryService.DefaultLimit;
            if (take is < 1 or > UserDirectoryService.MaxLimit)
            {
                return ApiProblems.From(ServiceError.BadRequest("invalid_request"), localizer);
            }

            var found = await service.SearchAsync(search, take, ct);
            return Results.Ok(new UserSearchResponse([.. found.Select(UserSummary.From)]));
        });

        return api;
    }
}
