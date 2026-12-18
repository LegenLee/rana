using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rana.Api.Features.Admin;
using Rana.Data;

namespace Rana.Api.Tests;

// 2026-12-16 같은 테스트를 PostgreSQL에서도 돌릴 수 있게 함.
/// <summary>
/// 테스트마다 임시 폴더에 DB와 키를 따로 두는 서버. RANA_TEST_POSTGRES가 있으면 그 PostgreSQL 서버에 DB를 따로 만들어 쓰고, 끝나면 지운다 (PostgresFactAttribute). settings로 설정 값을 더하고, services로 서비스를 바꾸거나 더한다
/// (예: 저장 실패를 흉내 내는 EF 인터셉터를 IInterceptor로 등록).
/// </summary>
public sealed class RanaApiFactory(IReadOnlyDictionary<string, string>? settings = null, Action<IServiceCollection>? services = null)
    : WebApplicationFactory<Program>
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rana-tests", Guid.NewGuid().ToString("N"));

    private readonly string _databaseName = $"rana_test_{Guid.NewGuid():N}";

    /// <summary>테스트 서버들이 함께 돌아도 PostgreSQL의 연결 수(기본 100)를 넘지 않게 풀을 작게 두고 빨리 놓는다.</summary>
    private NpgsqlConnectionStringBuilder Postgres => new(PostgresFactAttribute.ServerConnectionString)
    {
        Database = _databaseName,
        MaxPoolSize = 20,
        ConnectionIdleLifetime = 5,
        ConnectionPruningInterval = 2,
    };

    public string DataDirectory => Path.Combine(_root, "data");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_root);
        builder.UseSetting("Database:Provider", PostgresFactAttribute.Enabled ? "postgres" : "sqlite");
        builder.UseSetting("ConnectionStrings:Rana", PostgresFactAttribute.Enabled ? Postgres.ConnectionString : $"Data Source={Path.Combine(_root, "rana.db")}");
        builder.UseSetting("Rana:DataDirectory", DataDirectory);
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        if (services is not null)
        {
            builder.ConfigureTestServices(services);
        }
    }

    /// <summary>
    /// 서비스를 바로 불러 사용자를 만든다. 비밀번호를 주지 않으면 일회용 비밀번호를 돌려준다.
    /// roleIds를 주지 않으면 기본 역할을 받는다 (API와 같다).
    /// </summary>
    public async Task<CreatedUser> CreateUserAsync(string username, string? password, bool isAdmin = false, string? locale = null, IReadOnlyList<Guid>? roleIds = null)
    {
        await using var scope = Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<UserAdminService>();
        var result = await service.CreateAsync(
            new CreateUserCommand(username, password, Name: null, Email: null, Locale: locale, TimeZone: null, isAdmin, roleIds),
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
        if (PostgresFactAttribute.Enabled)
        {
            DropDatabase();
        }
        else
        {
            SqliteConnection.ClearAllPools();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 임시 폴더라 남아도 괜찮다.
        }
    }

    private void DropDatabase()
    {
        using (var pooled = new NpgsqlConnection(Postgres.ConnectionString))
        {
            NpgsqlConnection.ClearPool(pooled);
        }

        using var server = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(PostgresFactAttribute.ServerConnectionString) { Pooling = false }.ConnectionString);
        server.Open();
        using var drop = server.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS {_databaseName} WITH (FORCE)";
        drop.ExecuteNonQuery();
    }
}
