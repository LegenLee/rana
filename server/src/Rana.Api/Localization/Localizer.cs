using Microsoft.Net.Http.Headers;
using Rana.Api.Auth;

namespace Rana.Api.Localization;

/// <summary>
/// 요청의 언어로 문구를 만든다. 언어는 요청마다 한 번 정한다:
/// 로그인한 사용자의 Locale → Accept-Language → 서버 기본 언어(Rana:DefaultLocale).
/// </summary>
public sealed class Localizer(MessageCatalog catalog)
{
    public string Locale { get; private set; } = catalog.DefaultLocale;

    public string Text(string key, IReadOnlyDictionary<string, object>? parameters = null) =>
        catalog.Get(Locale, key, parameters);

    /// <summary>요청 언어를 정한다. 요청 시작 때 부르고, 사용자가 자기 언어를 바꾼 뒤에도 다시 부른다 (그래서 처음에 기본값으로 되돌린다).</summary>
    internal async Task ResolveAsync(HttpContext context, CurrentUser currentUser)
    {
        Locale = catalog.DefaultLocale;
        if (await currentUser.GetAsync(context.RequestAborted) is { Locale: { } userLocale } && catalog.Resolve(userLocale) is { } fromUser)
        {
            Locale = fromUser;
            return;
        }

        // q=0은 "이 언어는 받지 않겠다"는 뜻이라 후보에서 뺀다.
        var accepted = StringWithQualityHeaderValue.ParseList(context.Request.Headers.AcceptLanguage)
            .Where(value => value.Quality is null or > 0)
            .OrderByDescending(value => value.Quality ?? 1)
            .Select(value => catalog.Resolve(value.Value.Value))
            .FirstOrDefault(locale => locale is not null);
        if (accepted is not null)
        {
            Locale = accepted;
        }
    }
}

public static class LocalizationSetup
{
    public static IServiceCollection AddRanaLocalization(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(new MessageCatalog(configuration["Rana:DefaultLocale"] ?? "ko"));
        services.AddScoped<Localizer>();
        return services;
    }

    /// <summary>인증 다음에 둔다. 로그인한 사용자의 Locale을 알아야 하기 때문이다.</summary>
    public static IApplicationBuilder UseRequestLocale(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var localizer = context.RequestServices.GetRequiredService<Localizer>();
            await localizer.ResolveAsync(context, context.RequestServices.GetRequiredService<CurrentUser>());
            context.Response.Headers.ContentLanguage = localizer.Locale;
            await next(context);
        });
}
