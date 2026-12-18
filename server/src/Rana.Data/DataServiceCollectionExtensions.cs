using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Rana.Data;

public static class DataServiceCollectionExtensions
{
    /// <summary>설정의 Database:Provider(sqlite, postgres)에 따라 DB를 연결한다.</summary>
    public static IServiceCollection AddRanaData(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = configuration["Database:Provider"] ?? "sqlite";
        var connectionString = configuration.GetConnectionString("Rana") ?? "Data Source=rana.db";

        services.AddDbContext<RanaDbContext>((serviceProvider, options) =>
        {
            ConfigureProvider(options, provider, connectionString);
            options.AddInterceptors(NulCharacterInterceptor.Instance);
            // 운영에서는 등록된 것이 없다. 테스트가 저장 실패나 요청 취소를 흉내 낼 때 등록한다.
            options.AddInterceptors(serviceProvider.GetServices<IInterceptor>());
        });
        return services;
    }

    /// <summary>
    /// 제공자를 고르고 snake_case 이름 규칙을 건다. EF Core 마이그레이션은 제공자마다 따로 관리하므로
    /// 마이그레이션 어셈블리도 제공자별로 고른다. 테스트에서도 이 함수를 써서 운영과 같은 모델을 만든다.
    /// </summary>
    public static DbContextOptionsBuilder ConfigureProvider(DbContextOptionsBuilder options, string provider, string connectionString)
    {
        switch (provider.ToLowerInvariant())
        {
            case "sqlite":
                options.UseSqlite(connectionString, x => x.MigrationsAssembly("Rana.Data.Migrations.Sqlite"));
                break;
            case "postgres":
                options.UseNpgsql(connectionString, x => x.MigrationsAssembly("Rana.Data.Migrations.Postgres"));
                break;
            default:
                throw new InvalidOperationException($"Unsupported database provider: {provider} (expected sqlite or postgres).");
        }

        return options.UseSnakeCaseNamingConvention();
    }
}
