using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>Before는 커서다: 그 이력보다 앞의 것을 준다.</summary>
public sealed record TaskHistoryQuery(Guid? Before, int Limit)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

/// <summary>
/// 이력 한 줄. Old와 New에는 담당자 항목이면 그 사람(OldUser, NewUser)이 따로 붙는다.
/// 목록에서는 본문 항목의 Old를 비운다 (본문 전체라 크다). 하나를 읽으면 전과 후의 본문을 모두 담는다.
/// </summary>
public sealed record TaskHistoryRow(Guid Id, string Field, string? Old, string? New, string? Cause, User Actor, ChangeVia Via, DateTime ChangedAt)
{
    public User? OldUser { get; init; }
    public User? NewUser { get; init; }
}

/// <summary>작업 이력을 읽는다. 그 작업을 볼 수 있으면 볼 수 있다. HTTP는 모른다. 쓰기는 TaskHistoryWriter가 한다.</summary>
public sealed class TaskHistoryService(RanaDbContext db, TaskAccess access)
{
    /// <summary>최신순이다. 커서의 이력이 이 작업의 것이 아니면 400 invalid_request다 (어디서부터인지 알 수 없다).</summary>
    public async Task<ServiceResult<List<TaskHistoryRow>>> ListAsync(Guid taskId, TaskHistoryQuery query, CancellationToken cancellationToken)
    {
        if ((await access.GateAsync(taskId, cancellationToken)).Error is { } problem)
        {
            return problem;
        }

        var entries = db.TaskHistory.Where(h => h.TaskId == taskId);
        if (query.Before is { } before)
        {
            var cursor = await entries.Where(h => h.Id == before).Select(h => new { h.ChangedAt }).SingleOrDefaultAsync(cancellationToken);
            if (cursor is null)
            {
                return ServiceError.BadRequest("invalid_request");
            }

            entries = entries.Where(h => h.ChangedAt < cursor.ChangedAt || (h.ChangedAt == cursor.ChangedAt && h.Id.CompareTo(before) < 0));
        }

        return await RowsAsync(entries, query.Limit, cancellationToken);
    }

    /// <summary>이력 하나. 본문이면 고치기 전과 후의 본문을 함께 담는다 (화면에서 둘을 견주어 보여 준다).</summary>
    public async Task<ServiceResult<TaskHistoryRow>> GetAsync(Guid taskId, Guid historyId, CancellationToken cancellationToken)
    {
        if ((await access.GateAsync(taskId, cancellationToken)).Error is { } problem)
        {
            return problem;
        }

        var row = (await RowsAsync(db.TaskHistory.Where(h => h.TaskId == taskId && h.Id == historyId), 1, cancellationToken)).SingleOrDefault();
        if (row is null)
        {
            return ServiceError.NotFound("task_history_not_found");
        }

        if (row.Field != TaskHistoryFields.Content)
        {
            return row;
        }

        // 후의 본문은 저장하지 않는다. 바로 다음에 고칠 때 남긴 전의 본문이고, 그 뒤로 고친 적이 없으면 지금 본문이다.
        // 본문을 고칠 때는 프로젝트를 잠그고 앞선 이력보다 늦은 시각을 쓰므로(TaskService.NextChangeTimeAsync), 시각만으로 순서가 정해진다.
        var old = await db.TaskHistory.Where(h => h.Id == historyId).Select(h => h.OldValue).SingleOrDefaultAsync(cancellationToken);
        // 지금 본문을 먼저 읽는다. 다음 이력을 찾은 뒤에 읽으면, 그 사이에 고친 본문을 이 이력의 후로 잘못 준다.
        var current = await db.Tasks.Where(t => t.Id == taskId).Select(t => t.Content).SingleOrDefaultAsync(cancellationToken);
        var next = await db.TaskHistory
            .Where(h => h.TaskId == taskId && h.Field == TaskHistoryFields.Content && h.ChangedAt > row.ChangedAt)
            .OrderBy(h => h.ChangedAt)
            .Select(h => new { h.OldValue })
            .FirstOrDefaultAsync(cancellationToken);
        var after = next is not null ? next.OldValue : current;
        return row with { Old = old, New = after };
    }

    private async Task<List<TaskHistoryRow>> RowsAsync(IQueryable<TaskHistory> entries, int limit, CancellationToken cancellationToken)
    {
        var rows = await entries.AsNoTracking()
            .Join(db.Users, h => h.ActorId, u => u.Id, (h, actor) => new { h, actor })
            .OrderByDescending(x => x.h.ChangedAt).ThenByDescending(x => x.h.Id)
            .Take(limit)
            .Select(x => new TaskHistoryRow(
                x.h.Id,
                x.h.Field,
                x.h.Field == TaskHistoryFields.Content ? null : x.h.OldValue,
                x.h.NewValue,
                x.h.Cause,
                x.actor,
                x.h.Via,
                x.h.ChangedAt))
            .ToListAsync(cancellationToken);

        // 사용자는 영구 삭제하지 않으므로 늘 찾을 수 있다.
        var userIds = rows
            .Where(r => r.Field == TaskHistoryFields.Assignee)
            .SelectMany(r => new[] { r.Old, r.New })
            .OfType<string>()
            .Select(Guid.Parse)
            .Distinct()
            .ToList();
        var users = userIds.Count == 0
            ? []
            : await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, cancellationToken);
        User? UserOf(string? id) => id is null ? null : users.GetValueOrDefault(Guid.Parse(id));
        return [.. rows.Select(r => r.Field == TaskHistoryFields.Assignee ? r with { OldUser = UserOf(r.Old), NewUser = UserOf(r.New) } : r)];
    }
}
