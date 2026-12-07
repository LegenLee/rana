using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Admin;
using Rana.Data;

namespace Rana.Api.Tests;

/// <summary>테스트마다 임시 폴더에 DB와 키를 따로 두는 서버.</summary>
public sealed class RanaApiFactory : WebApplicationFactory<Program>
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rana-tests", Guid.NewGuid().ToString("N"));

    public string DataDirectory => Path.Combine(_root, "data");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_root);
        builder.UseSetting("Database:Provider", "sqlite");
        builder.UseSetting("ConnectionStrings:Rana", $"Data Source={Path.Combine(_root, "rana.db")}");
        builder.UseSetting("Rana:DataDirectory", DataDirectory);
    }

    /// <summary>서비스를 바로 불러 사용자를 만든다. 비밀번호를 주지 않으면 일회용 비밀번호를 돌려준다.</summary>
    public async Task<CreatedUser> CreateUserAsync(string username, string? password, bool isAdmin = false, string? locale = null)
    {
        await using var scope = Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<UserAdminService>();
        var result = await service.CreateAsync(
            new CreateUserCommand(username, password, Name: null, Email: null, Locale: locale, TimeZone: null, isAdmin),
            CancellationToken.None);
        return result.Value ?? throw new InvalidOperationException(result.Error?.Code);
    }

    /// <summary>테스트 준비나 확인을 위해 DB를 직접 고친다. 끝나면 저장한다.</summary>
    public async Task WithDbAsync(Action<RanaDbContext> change)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RanaDbContext>();
        change(db);
        await db.SaveChangesAsync();
    }

    /// <summary>DB에서 값을 읽는다.</summary>
    public async Task<T> QueryDbAsync<T>(Func<RanaDbContext, T> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return query(scope.ServiceProvider.GetRequiredService<RanaDbContext>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 임시 폴더라 남아도 괜찮다.
        }
    }
}
