using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Audit;

public sealed record AuditQuery(
    Guid? Before,
    int Limit,
    string? Event,
    Guid? ActorId,
    string? TargetType,
    Guid? TargetId,
    Guid? ProjectId,
    DateTime? From,
    DateTime? To)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

/// <summary>목록의 한 줄. 행위자의 아이디와 이름을 함께 싣는다 (사용자는 영구 삭제하지 않으므로 늘 찾을 수 있다).</summary>
public sealed record AuditRow(AuditLog Log, string? ActorUsername, string? ActorName);

/// <summary>감사 기록을 읽고 보관 기간이 지난 것을 지운다. HTTP는 모른다. 쓰기는 AuditWriter가 한다.</summary>
public sealed class AuditService(RanaDbContext db, AuditWriter audit, TimeProvider time, IConfiguration configuration)
{
    /// <summary>보관 기간의 하한. 관리자가 보관 기간을 줄여 자기 흔적을 지우지 못하게 한다.</summary>
    public static readonly TimeSpan MinRetention = TimeSpan.FromDays(90);

    /// <summary>양이 많은 사건의 보관 기간 (AuditRetentionClass.Short)</summary>
    public TimeSpan ShortRetention =>
        Floor(TimeSpan.FromDays(configuration.GetValue("Rana:Audit:ShortRetentionDays", 90)));

    /// <summary>그 밖의 사건의 보관 기간 (AuditRetentionClass.Long)</summary>
    public TimeSpan LongRetention =>
        Floor(TimeSpan.FromDays(configuration.GetValue("Rana:Audit:LongRetentionDays", 365)));

    /// <summary>
    /// 최신순 목록. before는 커서다: 그 기록보다 앞의 것을 준다. 그 기록이 없으면 null(잘못된 커서).
    /// 기간은 from을 포함하고 to를 뺀다.
    /// </summary>
    public async Task<IReadOnlyList<AuditRow>?> ListAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        var logs = db.AuditLogs.AsNoTracking();
        if (query.Before is { } before)
        {
            var cursor = await logs.Where(a => a.Id == before).Select(a => new { a.OccurredAt }).SingleOrDefaultAsync(cancellationToken);
            if (cursor is null)
            {
                return null;
            }

            logs = logs.Where(a => a.OccurredAt < cursor.OccurredAt || (a.OccurredAt == cursor.OccurredAt && a.Id.CompareTo(before) < 0));
        }

        if (query.Event is { } @event)
        {
            logs = logs.Where(a => a.Event == @event);
        }

        if (query.ActorId is { } actorId)
        {
            logs = logs.Where(a => a.ActorId == actorId);
        }

        if (query.TargetType is { } targetType)
        {
            logs = logs.Where(a => a.TargetType == targetType);
        }

        if (query.TargetId is { } targetId)
        {
            logs = logs.Where(a => a.TargetId == targetId);
        }

        if (query.ProjectId is { } projectId)
        {
            logs = logs.Where(a => a.ProjectId == projectId);
        }

        if (query.From is { } from)
        {
            logs = logs.Where(a => a.OccurredAt >= from);
        }

        if (query.To is { } to)
        {
            logs = logs.Where(a => a.OccurredAt < to);
        }

        var rows = await (
            from log in logs
            join user in db.Users on log.ActorId equals user.Id into actors
            from actor in actors.DefaultIfEmpty()
            orderby log.OccurredAt descending, log.Id descending
            select new { log, actor.Username, actor.Name })
            .Take(query.Limit)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new AuditRow(r.log, r.Username, r.Name))];
    }

    /// <summary>
    /// 보관 기간이 지난 기록을 지운다: 양이 많은 사건은 짧은 보관 기간, 그 밖은 긴 보관 기간 (둘 다 90일보다 짧게는 안 됨).
    /// 지운 것이 있으면 같은 트랜잭션에서 audit.purged를 남긴다. 나중에 기록이 비어 있을 때 정리 때문인지 변조 때문인지 가르려는 것이다.
    /// </summary>
    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var shortBefore = now - ShortRetention;
        var longBefore = now - LongRetention;
        string[] shortEvents = [.. AuditEvents.All.Where(e => e.Value == AuditRetentionClass.Short).Select(e => e.Key)];

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var deleted = await db.AuditLogs
            .Where(a => shortEvents.Contains(a.Event) ? a.OccurredAt < shortBefore : a.OccurredAt < longBefore)
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted > 0)
        {
            audit.RunAs(AuditActor.System, AuditVia.Server);
            await audit.WriteAsync(new AuditEntry(AuditEvents.AuditPurged, AuditTargets.AuditLog, Details: new { deleted, shortBefore, longBefore }), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    private static TimeSpan Floor(TimeSpan retention) => retention < MinRetention ? MinRetention : retention;
}
