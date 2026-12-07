using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Rana.Api.Auth;
using Rana.Api.Features.Sessions;
using Rana.Api.Localization;
using Rana.Core.Entities;

namespace Rana.Api.Features.Auth;

/// <summary>HTTP 요청을 받아 AuthService, TokenService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth");

        auth.MapPost("/login", async (LoginRequest request, AuthService service, SessionService sessions, TokenService tokens, Localizer localizer, HttpContext http, CancellationToken ct) =>
        {
            if (AuthService.ClientNameProblem(request.ClientName) is { } clientNameProblem)
            {
                return ApiProblems.From(clientNameProblem, localizer);
            }

            var result = await service.LoginAsync(request.Username, request.Password, ct);
            if (result.Error is { } error)
            {
                return ApiProblems.From(error, localizer);
            }

            var user = result.Value!;
            var userAgent = request.Client == ClientKind.Web ? http.Request.Headers.UserAgent.ToString() : null;
            var session = await sessions.CreateAsync(user, request.Client, request.ClientName, userAgent, ct);
            if (request.Client == ClientKind.Web)
            {
                await SignInCookieAsync(http, user, session.Id);
                return Results.Ok(new LoginResponse(UserResponse.From(user), null));
            }

            var pair = await tokens.IssueAsync(user, session, ct);
            return Results.Ok(new LoginResponse(UserResponse.From(user), pair));
        }).AllowAnonymous();

        auth.MapPost("/refresh", async (RefreshRequest request, TokenService tokens, Localizer localizer, CancellationToken ct) =>
        {
            var result = await tokens.RefreshAsync(request.RefreshToken, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new LoginResponse(UserResponse.From(result.Value.User), result.Value.Tokens));
        }).AllowAnonymous();

        // 로그인한 뒤에 받는다. 토큰은 로그인한 사용자에게 묶이므로 로그인 전에 받은 것은 쓸 수 없다.
        auth.MapGet("/csrf", (IAntiforgery antiforgery, HttpContext http) =>
            Results.Ok(new CsrfResponse(antiforgery.GetAndStoreTokens(http).RequestToken!)))
            .RequireAuthorization();

        var signedIn = auth.MapGroup("").RequireAuthorization().AddEndpointFilter<CsrfFilter>();

        // 지금 세션을 끝낸다. 웹 쿠키든 데스크톱·앱의 토큰이든 그 세션의 것은 다음 요청부터 막힌다.
        signedIn.MapPost("/logout", async (SessionService sessions, CurrentUser current, HttpContext http, CancellationToken ct) =>
        {
            if (current.SessionId is { } sessionId)
            {
                await sessions.RevokeAsync(sessionId, current.Id!.Value, ct);
            }

            await http.SignOutAsync(AuthSchemes.Cookie);
            return Results.NoContent();
        });

        // 웹은 지금 세션을 남기고 새 쿠키를 받는다. 데스크톱과 앱은 모든 세션이 끝나므로 다시 로그인한다.
        signedIn.MapPost("/change-password", async (ChangePasswordRequest request, AuthService service, CurrentUser current, Localizer localizer, HttpContext http, CancellationToken ct) =>
        {
            var keep = current.IsCookieSession ? current.SessionId : null;
            var result = await service.ChangePasswordAsync(current.Id!.Value, request.CurrentPassword, request.NewPassword, keep, ct);
            if (result.Error is { } error)
            {
                return ApiProblems.From(error, localizer);
            }

            if (keep is { } sessionId)
            {
                await SignInCookieAsync(http, result.Value!, sessionId);
            }

            return Results.NoContent();
        });

        return api;
    }

    public static RouteGroupBuilder MapMeEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/me", async (CurrentUser current, CancellationToken ct) =>
            await current.GetAsync(ct) is { } user ? Results.Ok(UserResponse.From(user)) : Results.Unauthorized())
            .RequireAuthorization()
            .WithTags("Me");
        return api;
    }

    private static Task SignInCookieAsync(HttpContext http, User user, Guid sessionId)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(RanaClaims.Subject, user.Id.ToString()),
                new Claim(RanaClaims.SecurityStamp, user.SecurityStamp),
                new Claim(RanaClaims.SessionId, sessionId.ToString()),
            ],
            AuthSchemes.Cookie,
            RanaClaims.Subject,
            roleType: null);

        return http.SignInAsync(AuthSchemes.Cookie, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
    }
}
