using Microsoft.AspNetCore.Antiforgery;
using Rana.Api.Localization;

namespace Rana.Api.Auth;

/// <summary>
/// 쿠키로 인증된 요청이 상태를 바꿀 때(GET, HEAD, OPTIONS 외) CSRF 토큰을 확인한다.
/// 토큰은 로그인한 뒤 GET /api/v1/auth/csrf로 받아 X-CSRF-TOKEN 헤더에 싣는다. Bearer 요청은 대상이 아니다.
/// </summary>
public sealed class CsrfFilter(IAntiforgery antiforgery, CurrentUser currentUser, Localizer localizer) : IEndpointFilter
{
    public const string HeaderName = "X-CSRF-TOKEN";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        if (currentUser.IsCookieSession && !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method))
        {
            try
            {
                await antiforgery.ValidateRequestAsync(context.HttpContext);
            }
            catch (AntiforgeryValidationException)
            {
                return ApiProblems.From(ServiceError.BadRequest("csrf_token_invalid"), localizer);
            }
        }

        return await next(context);
    }
}

/// <summary>
/// 일회용 비밀번호로 들어왔거나 비밀번호 변경이 필요한 사용자는 비밀번호를 바꾸기 전까지 다른 API를 쓸 수 없다.
/// /me, 비밀번호 변경, 로그아웃에는 붙이지 않는다.
/// </summary>
public sealed class PasswordChangeRequiredFilter(CurrentUser currentUser, Localizer localizer) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var user = await currentUser.GetAsync(context.HttpContext.RequestAborted);
        if (user is { MustChangePassword: true })
        {
            return ApiProblems.From(ServiceError.Forbidden("password_change_required"), localizer);
        }

        return await next(context);
    }
}
