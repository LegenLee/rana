namespace Rana.Api.Features.Sessions;

/// <summary>
/// 하루에 한 번 끝난 세션과 만료된 갱신 토큰을 지운다 (SessionService.PurgeAsync).
/// 서버를 자주 다시 켜도 정리가 되도록 켜고 1분 뒤에 한 번 돌고, 그 뒤로 24시간마다 돈다.
/// </summary>
public sealed class SessionCleanupService(IServiceScopeFactory scopes, TimeProvider time, ILogger<SessionCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, time, stoppingToken);
            using var timer = new PeriodicTimer(Interval, time);
            do
            {
                await PurgeOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 서버가 꺼지는 중.
        }
    }

    private async Task PurgeOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var (sessions, tokens) = await scope.ServiceProvider.GetRequiredService<SessionService>().PurgeAsync(stoppingToken);
            if (sessions > 0 || tokens > 0)
            {
                logger.LogInformation("Purged {Sessions} ended sessions and {Tokens} expired refresh tokens.", sessions, tokens);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 정리가 실패해도 서버는 계속 돈다. 다음 주기에 다시 시도한다.
            logger.LogWarning(exception, "Session cleanup failed.");
        }
    }
}
