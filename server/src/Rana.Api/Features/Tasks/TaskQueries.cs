using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>작업 하나와 딸린 것. 본문은 크므로 싣지 않는다 (TaskView).</summary>
public sealed record TaskRow(
    Guid Id,
    Guid ProjectId,
    string ProjectKey,
    int Number,
    string Title,
    TaskItemStatus Status,
    User? Assignee,
    User Author,
    DateOnly? StartDate,
    DateOnly? DueDate,
    DateTime? CompletedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? DeletedAt,
    int Version)
{
    /// <summary>이름 순이다.</summary>
    public IReadOnlyList<Tag> Tags { get; init; } = [];
}

/// <summary>작업과 상태, 작업 태그 기능이 함께 쓰는 질의.</summary>
public static class TaskQueries
{
    /// <summary>그 프로젝트의 상태. 칸반 열 순서대로다.</summary>
    public static Task<List<TaskItemStatus>> StatusesAsync(this RanaDbContext db, Guid projectId, bool tracked, CancellationToken cancellationToken) =>
        db.TaskStatuses
            .AsTracking(tracked ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking)
            .Where(s => s.ProjectId == projectId)
            .OrderBy(s => s.SortKey).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// 작업에 프로젝트 키, 상태, 담당자, 작성자, 태그를 붙여 읽는다. 칸반 순서(상태의 열 순서, 열 안의 순서)이고,
    /// trash면 휴지통에 늦게 들어간 것부터다. limit을 주면 offset부터 그만큼만 읽는다.
    /// </summary>
    public static async Task<List<TaskRow>> TaskRowsAsync(
        this RanaDbContext db, IQueryable<TaskItem> tasks, bool trash, int? limit, int offset, CancellationToken cancellationToken)
    {
        var joined =
            from task in tasks.AsNoTracking()
            join project in db.Projects on task.ProjectId equals project.Id
            join status in db.TaskStatuses on task.StatusId equals status.Id
            join author in db.Users on task.AuthorId equals author.Id
            join user in db.Users on task.AssigneeId equals (Guid?)user.Id into assignees
            from assignee in assignees.DefaultIfEmpty()
            select new { task, project.Key, status, author, assignee };
        var ordered = trash
            ? joined.OrderByDescending(x => x.task.DeletedAt).ThenByDescending(x => x.task.Id)
            : joined.OrderBy(x => x.status.SortKey).ThenBy(x => x.status.Id).ThenBy(x => x.task.SortKey).ThenBy(x => x.task.Id);
        var page = limit is { } take ? ordered.Skip(offset).Take(take) : ordered;
        var rows = await page
            .Select(x => new TaskRow(
                x.task.Id,
                x.task.ProjectId,
                x.Key,
                x.task.Number,
                x.task.Title,
                x.status,
                x.assignee,
                x.author,
                x.task.StartDate,
                x.task.DueDate,
                x.task.CompletedAt,
                x.task.CreatedAt,
                x.task.UpdatedAt,
                x.task.DeletedAt,
                x.task.Version))
            .ToListAsync(cancellationToken);

        var ids = rows.Select(r => r.Id).ToList();
        var tags = (await db.TaskTags.AsNoTracking()
                .Where(tt => ids.Contains(tt.TaskId))
                .Join(db.Tags, tt => tt.TagId, t => t.Id, (tt, tag) => new { tt.TaskId, tag })
                .OrderBy(x => x.tag.NormalizedName)
                .ToListAsync(cancellationToken))
            .ToLookup(x => x.TaskId, x => x.tag);
        return [.. rows.Select(r => r with { Tags = [.. tags[r.Id]] })];
    }

    /// <summary>고친 시각만 새로 적는다. 버전은 올리지 않는다 (엔터티로 저장하면 버전까지 오른다. RanaDbContext.Stamp).</summary>
    public static Task TouchAsync(this RanaDbContext db, Guid taskId, DateTime now, CancellationToken cancellationToken) =>
        db.Tasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, now), cancellationToken);

    /// <summary>작업 하나. 그사이 영구 삭제되었으면 null이다.</summary>
    public static async Task<TaskRow?> TaskRowAsync(this RanaDbContext db, Guid taskId, CancellationToken cancellationToken) =>
        (await db.TaskRowsAsync(db.Tasks.Where(t => t.Id == taskId), trash: false, limit: null, offset: 0, cancellationToken)).SingleOrDefault();
}
