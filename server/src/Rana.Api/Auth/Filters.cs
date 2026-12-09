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

/// <summary>CsrfFilter가 붙은 엔드포인트의 표시. 필터는 메타데이터에 드러나지 않아, 엔드포인트 목록 테스트가 이것으로 확인한다.</summary>
public sealed class CsrfProtectedMetadata;

/// <summary>PasswordChangeRequiredFilter가 붙은 엔드포인트의 표시 (CsrfProtectedMetadata와 같은 까닭).</summary>
public sealed class PasswordChangeRequiredMetadata;

/// <summary>필터와 그 표시를 함께 붙인다. 엔드포인트에는 AddEndpointFilter 대신 이것을 쓴다.</summary>
public static class RanaEndpointConventions
{
    public static TBuilder RequireCsrf<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter<TBuilder, CsrfFilter>();
        builder.WithMetadata(new CsrfProtectedMetadata());
        return builder;
    }

    public static TBuilder RequirePasswordChanged<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter<TBuilder, PasswordChangeRequiredFilter>();
        builder.WithMetadata(new PasswordChangeRequiredMetadata());
        return builder;
    }
}
