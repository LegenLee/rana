using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Rana.Api.Localization;
using Rana.Data;

namespace Rana.Api;

public static class ApiPipeline
{
    /// <summary>
    /// /api 아래 응답은 캐시하지 않는다. 토큰, 일회용 비밀번호, 개인 데이터가 브라우저나 중간 프록시의 캐시에 남지 않게 한다.
    /// </summary>
    public static IApplicationBuilder UseNoStoreForApi(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Headers.Pragma = "no-cache";
                    return Task.CompletedTask;
                });
            }

            return next(context);
        });

    /// <summary>
    /// 라우팅이나 엔드포인트가 본문 없이 낸 /api 오류에도 code가 든 problem 본문을 단다.
    /// 없는 경로(404), 허용하지 않는 메서드(405), JSON이 아닌 본문(415: 라우팅이 Content-Type으로 엔드포인트를 거르므로
    /// 바인딩 예외 없이 여기로 온다) 같은 것이다. 이미 본문이 있는 응답은 건드리지 않는다. code는 ApiProblems.CodeFor로 정한다.
    /// </summary>
    public static IApplicationBuilder UseProblemBodiesForApi(this IApplicationBuilder app) =>
        app.UseStatusCodePages(async context =>
        {
            var http = context.HttpContext;
            if (http.Response.StatusCode < 400 || !http.Request.Path.StartsWithSegments("/api"))
            {
                return;
            }

            var localizer = http.RequestServices.GetRequiredService<Localizer>();
            await ApiProblems.From(new ServiceError(http.Response.StatusCode, ApiProblems.CodeFor(http.Response.StatusCode)), localizer).ExecuteAsync(http);
        });
}

// 2026-12-16 NUL이 든 글자도 같은 모양으로 답함.
/// <summary>
/// 요청 본문을 읽을 수 없거나 필요한 값이 빠진 요청(바인딩 실패)과 NUL이 든 글자(NulCharacterInterceptor)를 우리 오류 모양(code: invalid_request)으로 답한다.
/// RouteHandlerOptions.ThrowOnBadRequest를 켜 두어야 바인딩 실패가 예외로 여기까지 온다.
/// </summary>
public sealed class BadRequestExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        int? status = exception switch
        {
            BadHttpRequestException badRequest => badRequest.StatusCode,
            // 저장하다 걸리면 EF가 DbUpdateException으로 감싼다.
            NulCharacterException or DbUpdateException { InnerException: NulCharacterException } => StatusCodes.Status400BadRequest,
            _ => null,
        };
        if (status is not { } statusCode)
        {
            return false;
        }

        var localizer = httpContext.RequestServices.GetRequiredService<Localizer>();
        await ApiProblems.From(new ServiceError(statusCode, "invalid_request"), localizer).ExecuteAsync(httpContext);
        return true;
    }
}
