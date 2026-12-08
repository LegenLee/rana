using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Auth;
using Rana.Api.Localization;
using Rana.Data;

namespace Rana.Api.Features.Profiles;

/// <summary>로그인한 사용자 자신. HTTP 요청을 받아 ProfileService를 부르기만 한다.</summary>
public static class ProfileEndpoints
{
    public static RouteGroupBuilder MapMeEndpoints(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me").WithTags("Me").RequireAuthorization();

        me.MapGet("", async (CurrentUser current, CancellationToken ct) =>
            await current.GetAsync(ct) is { } user ? Results.Ok(UserResponse.From(user)) : Results.Unauthorized());

        // 비밀번호를 바꾸기 전에도 고칠 수 있다. 첫 로그인 화면 하나에서 비밀번호와 프로필을 함께 정하게 하려는 것이다.
        me.MapPatch("", async (UpdateProfileRequest request, CurrentUser current, ProfileService profiles, RanaDbContext db, Localizer localizer, HttpContext http, CancellationToken ct) =>
        {
            if (await current.GetAsync(ct) is not { } user)
            {
                return Results.Unauthorized();
            }

            var changes = new ProfileChanges(request.Name, request.Email, request.Locale, request.TimeZone);
            if (await profiles.ApplyAsync(user, changes, ct) is { } problem)
            {
                return ApiProblems.From(problem, localizer);
            }

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
            {
                // 이메일을 확인한 뒤 다른 사용자가 같은 이메일을 먼저 저장한 경우
                return ApiProblems.From(ServiceError.Conflict("email_taken"), localizer);
            }

            // 언어를 바꿨으면 이 응답부터 새 언어로 답한다.
            await localizer.ResolveAsync(http, current);
            http.Response.Headers.ContentLanguage = localizer.Locale;
            return Results.Ok(UserResponse.From(user));
        }).AddEndpointFilter<CsrfFilter>();

        return api;
    }
}
