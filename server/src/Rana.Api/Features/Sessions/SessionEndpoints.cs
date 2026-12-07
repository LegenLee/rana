using Microsoft.AspNetCore.Authentication;
using Rana.Api.Auth;
using Rana.Api.Localization;
using Rana.Core.Entities;

namespace Rana.Api.Features.Sessions;

public sealed record SessionResponse(
    Guid Id,
    ClientKind Client,
    string? ClientName,
    string? UserAgent,
    DateTime CreatedAt,
    DateTime LastSeenAt,
    DateTime ExpiresAt,
    bool Current);

/// <summary>로그인된 기기 목록과 다른 기기 로그아웃. HTTP 요청을 받아 SessionService를 부르기만 한다.</summary>
public static class SessionEndpoints
{
    public static RouteGroupBuilder MapSessionEndpoints(this RouteGroupBuilder api)
    {
        var sessions = api.MapGroup("/me/sessions")
            .WithTags("Sessions")
            .RequireAuthorization()
            .AddEndpointFilter<CsrfFilter>()
            .AddEndpointFilter<PasswordChangeRequiredFilter>();

        sessions.MapGet("", async (SessionService service, CurrentUser current, CancellationToken ct) =>
        {
            var list = await service.ListActiveAsync(current.Id!.Value, ct);
            return Results.Ok(list.Select(s => new SessionResponse(
                s.Id, s.Client, s.ClientName, s.UserAgent, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.Id == current.SessionId)));
        });

        // 남의 세션 id를 주면 없는 것처럼 404로 답한다 (있는지 알려 주지 않는다).
        sessions.MapDelete("/{id:guid}", async (Guid id, SessionService service, CurrentUser current, Localizer localizer, HttpContext http, CancellationToken ct) =>
        {
            if (!await service.RevokeAsync(id, current.Id!.Value, ct))
            {
                return ApiProblems.From(ServiceError.NotFound("session_not_found"), localizer);
            }

            if (id == current.SessionId && current.IsCookieSession)
            {
                await http.SignOutAsync(AuthSchemes.Cookie);
            }

            return Results.NoContent();
        });

        return api;
    }
}
