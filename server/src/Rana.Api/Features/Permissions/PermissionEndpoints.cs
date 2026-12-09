using Rana.Api.Auth;
using Rana.Api.Localization;
using Rana.Core.Permissions;

namespace Rana.Api.Features.Permissions;

/// <summary>동작 목록과 내 권한. 화면이 버튼을 보이거나 숨길 때 쓴다 (실제 검사는 서버가 요청마다 한다).</summary>
public static class PermissionEndpoints
{
    public static RouteGroupBuilder MapPermissionEndpoints(this RouteGroupBuilder api)
    {
        // 역할 편집 화면이 쓰는 목록이지만, 로그인한 누구나 읽어도 드러나는 것이 없다.
        api.MapGet("/permissions/actions", (Localizer localizer) =>
                Results.Ok(new ActionListResponse([.. ActionCatalog.All.Select(a => new ActionResponse(a.Key, a.Scope, localizer.Text($"actions.{a.Key}")))])))
            .WithTags("Permissions")
            .RequireAuthorization()
            .RequirePasswordChanged();

        api.MapGet("/me/permissions", async (CurrentUser current, PermissionService permissions, CancellationToken ct) =>
            {
                if (await current.GetAsync(ct) is not { } user)
                {
                    return Results.Unauthorized();
                }

                var granted = await permissions.SystemActionsAsync(ct);
                var actions = SystemActions.All
                    .Where(a => user.IsAdmin || granted.Contains(a.Key))
                    .Select(a => a.Key);
                return Results.Ok(new MyPermissionsResponse(user.IsAdmin, [.. actions]));
            })
            .WithTags("Me")
            .RequireAuthorization()
            .RequirePasswordChanged();

        return api;
    }
}
