namespace Rana.Api.Features.Audit;

/// <summary>
/// 하루에 한 번 보관 기간이 지난 감사 기록을 지운다 (AuditService.PurgeAsync).
/// SessionCleanupService처럼 켜고 1분 뒤에 한 번 돌고, 그 뒤로 24시간마다 돈다. 실패해도 서버는 계속 돈다.
/// </summary>
public sealed class AuditRetentionService(IServiceScopeFactory scopes, TimeProvider time, ILogger<AuditRetentionService> logger) : BackgroundService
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
            var deleted = await scope.ServiceProvider.GetRequiredService<AuditService>().PurgeAsync(stoppingToken);
            if (deleted > 0)
            {
                logger.LogInformation("Purged {Count} audit log entries past their retention.", deleted);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Audit log purge failed.");
        }
    }
}
