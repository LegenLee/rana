using Rana.Api.Features.Admin;
using Rana.Api.Features.Audit;
using Rana.Api.Localization;
using Rana.Core.Entities;

namespace Rana.Api.Commands;

/// <summary>
/// 첫 관리자는 서버 명령으로만 만든다: <c>Rana.Api create-admin &lt;아이디&gt;</c>.
/// "사용자가 없으면 웹에서 첫 관리자를 만드는 화면"은 설치 직후 남이 먼저 차지할 틈이 생겨 두지 않는다.
/// 일회용 비밀번호를 만들어 터미널에 한 번 보여 준다. 출력은 서버 기본 언어(Rana:DefaultLocale), 시각은 서버의 시간대로 한다.
/// </summary>
public static class CreateAdminCommand
{
    public const string Name = "create-admin";

    /// <summary>
    /// 인자 어디에든 create-admin이 있으면 이 명령으로 본다 (앞에 --environment 같은 옵션이 와도 된다).
    /// 바로 뒤의 값이 아이디다. 없거나 옵션이면 username은 null이고, 이때는 사용법을 보여 주고 실패로 끝낸다.
    /// </summary>
    public static bool IsInvoked(string[] args, out string? username)
    {
        var index = Array.IndexOf(args, Name);
        username = index >= 0 && index + 1 < args.Length && !args[index + 1].StartsWith('-') ? args[index + 1] : null;
        return index >= 0;
    }

    public static async Task<int> PrintUsageAsync(IServiceProvider services)
    {
        var catalog = services.GetRequiredService<MessageCatalog>();
        await Console.Error.WriteLineAsync(catalog.Get(catalog.DefaultLocale, "server.createAdmin.usage"));
        return 2;
    }

    public static async Task<int> RunAsync(IServiceProvider services, string username)
    {
        await using var scope = services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<UserAdminService>();
        // 감사 기록에는 서버 명령이 한 일로 남긴다.
        scope.ServiceProvider.GetRequiredService<AuditWriter>().RunAs(AuditActor.ServerCommand, AuditVia.Cli);
        var catalog = scope.ServiceProvider.GetRequiredService<MessageCatalog>();
        var locale = catalog.DefaultLocale;

        var result = await service.CreateAsync(
            new CreateUserCommand(username, Password: null, Name: null, Email: null, Locale: null, TimeZone: null, IsAdmin: true),
            CancellationToken.None);

        if (result.Error is { } error)
        {
            var reason = $"{catalog.Get(locale, $"errors.{error.Code}", error.Params)} ({error.Code})";
            await Console.Error.WriteLineAsync(catalog.Get(locale, "server.createAdmin.failed", Params(("reason", reason))));
            return 1;
        }

        var created = result.Value!;
        var expiresUtc = DateTime.SpecifyKind(created.User.PasswordExpiresAt!.Value, DateTimeKind.Utc);
        var expiresLocal = new DateTimeOffset(expiresUtc).ToOffset(TimeZoneInfo.Local.GetUtcOffset(expiresUtc));

        Console.WriteLine(catalog.Get(locale, "server.createAdmin.created", Params(("username", created.User.Username))));
        Console.WriteLine(catalog.Get(locale, "server.createAdmin.oneTimePassword", Params(("password", created.OneTimePassword!))));
        Console.WriteLine(catalog.Get(locale, "server.createAdmin.expires", Params(("expiresAt", expiresLocal.ToString("yyyy-MM-dd HH:mm zzz")))));
        return 0;
    }

    private static Dictionary<string, object> Params(params (string Key, object Value)[] items) =>
        items.ToDictionary(item => item.Key, item => item.Value);
}
