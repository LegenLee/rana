namespace Rana.Api.Tests;

/// <summary>
/// PostgreSQL에서만 뜻이 있는 테스트. SQLite는 쓰기를 원래 한 줄로 세우므로, 잠금이 빠져도 SQLite에서는 드러나지 않는다.
/// 환경 변수 RANA_TEST_POSTGRES에 서버의 연결 문자열(DB를 만들 수 있는 계정)을 주면 이것을 포함한 모든 테스트가 PostgreSQL에서 돌고, 없으면 건너뛴다.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresFactAttribute : FactAttribute
{
    public static readonly string? ServerConnectionString = Environment.GetEnvironmentVariable("RANA_TEST_POSTGRES") is { Length: > 0 } value ? value : null;

    public static bool Enabled => ServerConnectionString is not null;

    public PostgresFactAttribute()
    {
        if (!Enabled)
        {
            Skip = "Needs PostgreSQL. Set RANA_TEST_POSTGRES to a server connection string.";
        }
    }
}

/// <summary>DB에 넣었다가 읽어도 같은 시각. PostgreSQL은 마이크로초까지만 담는다.</summary>
public static class TestTime
{
    public static DateTime UtcNow
    {
        get
        {
            var now = DateTime.UtcNow;
            return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        }
    }
}
