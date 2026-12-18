using Rana.Api.Features.Tasks;

namespace Rana.Api.Features.Projects;

// 2026-12-16 작업의 휴지통도 함께 정리함.
/// <summary>
/// 하루에 한 번 휴지통 보관 기간이 지난 프로젝트와 작업을 영구 삭제한다 (ProjectService와 TaskTrashService의 PurgeExpiredAsync).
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
                await PurgeOnceAsync("projects", services => services.GetRequiredService<ProjectService>().PurgeExpiredAsync(stoppingToken));
                await PurgeOnceAsync("tasks", services => services.GetRequiredService<TaskTrashService>().PurgeExpiredAsync(stoppingToken));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 서버가 꺼지는 중.
        }
    }

    /// <summary>하나가 실패해도 다른 하나는 정리한다.</summary>
    private async Task PurgeOnceAsync(string kind, Func<IServiceProvider, Task<int>> purge)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var purged = await purge(scope.ServiceProvider);
            if (purged > 0)
            {
                logger.LogInformation("Purged {Count} {Kind} whose trash retention ended.", purged, kind);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 정리가 실패해도 서버는 계속 돈다. 다음 주기에 다시 시도한다.
            logger.LogWarning(exception, "Trash cleanup failed for {Kind}.", kind);
        }
    }
}
