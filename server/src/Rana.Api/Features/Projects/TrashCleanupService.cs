namespace Rana.Api.Features.Projects;

/// <summary>
/// 하루에 한 번 휴지통 보관 기간이 지난 프로젝트를 영구 삭제한다 (ProjectService.PurgeExpiredAsync).
/// SessionCleanupService처럼 켜고 1분 뒤에 한 번 돌고, 그 뒤로 24시간마다 돈다. 실패해도 서버는 계속 돈다.
/// </summary>
public sealed class TrashCleanupService(IServiceScopeFactory scopes, TimeProvider time, ILogger<TrashCleanupService> logger) : BackgroundService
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
            var purged = await scope.ServiceProvider.GetRequiredService<ProjectService>().PurgeExpiredAsync(stoppingToken);
            if (purged > 0)
            {
                logger.LogInformation("Purged {Projects} projects whose trash retention ended.", purged);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 정리가 실패해도 서버는 계속 돈다. 다음 주기에 다시 시도한다.
            logger.LogWarning(exception, "Trash cleanup failed.");
        }
    }
}
