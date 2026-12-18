using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Projects;
using Rana.Api.Json;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>제목만 있으면 된다. 상태를 생략하면 기본 상태(TaskRules.DefaultStatus)다.</summary>
public sealed record CreateTaskCommand(
    string? Title,
    string? Content,
    Guid? StatusId,
    Guid? AssigneeId,
    DateOnly? StartDate,
    DateOnly? DueDate,
    IReadOnlyList<Guid>? TagIds);

/// <summary>보낸 것만 바꾸고, null을 보내면 지운다 (제목은 지울 수 없다). Version은 고치기 전에 읽은 값이다.</summary>
public sealed record UpdateTaskCommand(
    int Version,
    Optional<string?> Title,
    Optional<string?> Content,
    Optional<Guid?> AssigneeId,
    Optional<DateOnly?> StartDate,
    Optional<DateOnly?> DueDate);

/// <summary>
/// 작업을 StatusId의 열로 옮긴다. AfterTaskId는 그 열에서 바로 위에 올 작업이다: null이면 맨 위, 생략하면 맨 아래다.
/// 생략하고 이미 그 상태에 있으면 자리도 그대로 둔다 (순서를 모르는 LLM이 같은 상태로 옮겨도 순서가 흐트러지지 않게).
/// </summary>
public sealed record MoveTaskCommand(Guid StatusId, Optional<Guid?> AfterTaskId);

/// <summary>칸반과 목록. Trashed면 휴지통의 것만 준다 (프로젝트를 관리하는 사람만).</summary>
public sealed record TaskQuery(
    Guid? StatusId,
    TaskStatusCategory? Category,
    Guid? AssigneeId,
    bool Unassigned,
    Guid? TagId,
    string? Search,
    bool Trashed,
    int Limit,
    int Offset)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

public sealed record TaskPage(IReadOnlyList<TaskRow> Tasks, int Total);

/// <summary>작업 하나와 본문.</summary>
public sealed record TaskView(TaskRow Task, string? Content);

/// <summary>
/// 작업 만들기, 읽기, 고치기, 옮기기, 태그 붙이기 (기획 문서 2026-12-16 결정). HTTP는 모른다. 휴지통은 TaskTrashService가 한다.
/// 바꾸는 일은 모두 프로젝트를 잠그고 하며(ProjectLock), 바뀐 항목마다 작업 이력을 같은 트랜잭션에서 남긴다. 바뀐 것이 없으면 저장하지도 기록하지도 않는다.
/// 버전은 제목, 본문, 담당자, 날짜를 고칠 때만 보고 올린다. 상태와 순서, 태그는 버전과 상관없이 바뀐다:
/// 긴 본문을 고치는 사이 누가 카드를 옮겨도 저장이 막히지 않게 하려는 것이다.
/// </summary>
public sealed class TaskService(RanaDbContext db, PermissionService permissions, TaskAccess access, CurrentUser currentUser, TaskHistoryWriter history, TimeProvider time)
{
    public async Task<ServiceResult<TaskPage>> ListAsync(Guid projectId, TaskQuery query, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if ((query.Trashed ? gate.CanManage() : gate.CanRead()) is { } problem)
        {
            return problem;
        }

        var tasks = db.Tasks.Where(t => t.ProjectId == projectId);
        tasks = query.Trashed ? tasks.Where(t => t.DeletedAt != null) : tasks.Where(t => t.DeletedAt == null);
        if (query.StatusId is { } statusId)
        {
            tasks = tasks.Where(t => t.StatusId == statusId);
        }

        if (query.Category is { } category)
        {
            tasks = tasks.Where(t => db.TaskStatuses.Any(s => s.Id == t.StatusId && s.Category == category));
        }

        if (query.AssigneeId is { } assigneeId)
        {
            tasks = tasks.Where(t => t.AssigneeId == assigneeId);
        }

        if (query.Unassigned)
        {
            tasks = tasks.Where(t => t.AssigneeId == null);
        }

        if (query.TagId is { } tagId)
        {
            tasks = tasks.Where(t => db.TaskTags.Any(tt => tt.TaskId == t.Id && tt.TagId == tagId));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // 소문자로 바꿔 비교한다 (SQLite의 lower는 ASCII만 바꾼다).
            var term = ProjectText.Normalize(query.Search);
            tasks = tasks.Where(t => t.Title.ToLower().Contains(term));
        }

        var total = await tasks.CountAsync(cancellationToken);
        return new TaskPage(await db.TaskRowsAsync(tasks, query.Trashed, query.Limit, query.Offset, cancellationToken), total);
    }

    public async Task<ServiceResult<TaskView>> GetAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var gate = await access.GateAsync(taskId, cancellationToken);
        return gate.Error is { } problem ? problem : await ViewAsync(taskId, cancellationToken);
    }

    /// <summary>작업 번호(RANA-123)로 읽는다. 꼴이 맞지 않거나 없는 번호, 볼 수 없는 작업은 모두 404 task_not_found다.</summary>
    public async Task<ServiceResult<TaskView>> GetByNumberAsync(string number, CancellationToken cancellationToken)
    {
        if (TaskNumber.Parse(number) is not var (projectKey, sequence))
        {
            return ServiceError.NotFound("task_not_found");
        }

        var taskId = await db.Tasks
            .Where(t => t.Number == sequence && db.Projects.Any(p => p.Id == t.ProjectId && p.Key == projectKey))
            .Select(t => (Guid?)t.Id)
            .SingleOrDefaultAsync(cancellationToken);
        return taskId is { } id ? await GetAsync(id, cancellationToken) : ServiceError.NotFound("task_not_found");
    }

    /// <summary>
    /// 상태의 맨 아래에 만든다. 상태, 담당자, 날짜, 태그를 함께 정할 수 있다 (task.create만 있으면 된다).
    /// 번호를 올리는 문장과 작업, 태그, 이력의 저장을 한 트랜잭션으로 묶는다. 실패하면 번호도 돌아가므로 빈 번호가 생기지 않는다.
    /// </summary>
    public async Task<ServiceResult<TaskView>> CreateAsync(Guid projectId, CreateTaskCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.TaskCreate) is { } denied)
        {
            return denied;
        }

        var (title, content) = (Title(command.Title), Content(command.Content));
        if ((title.Error ?? content.Error ?? Dates(command.StartDate, command.DueDate)) is { } problem)
        {
            return problem;
        }

        var created = await db.WithProjectLockAsync<Guid>(projectId, async () =>
        {
            var statuses = await db.StatusesAsync(projectId, tracked: false, cancellationToken);
            var status = command.StatusId is { } statusId ? statuses.Find(s => s.Id == statusId) : TaskRules.DefaultStatus(statuses);
            if (status is null)
            {
                return ServiceError.BadRequest("status_unknown");
            }

            if (command.AssigneeId is { } assigneeId && await AssigneeProblemAsync(projectId, assigneeId, cancellationToken) is { } notMember)
            {
                return notMember;
            }

            var wanted = (command.TagIds ?? []).Distinct().ToList();
            var tagIds = await db.Tags.Where(t => t.ProjectId == projectId && wanted.Contains(t.Id)).Select(t => t.Id).ToListAsync(cancellationToken);
            if (wanted.Except(tagIds).Select(id => (Guid?)id).FirstOrDefault() is { } unknown)
            {
                return ServiceError.BadRequest("tag_unknown", new Dictionary<string, object> { ["tagId"] = unknown });
            }

            await db.Projects
                .Where(p => p.Id == projectId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastTaskNumber, p => p.LastTaskNumber + 1), cancellationToken);
            var number = await db.Projects.Where(p => p.Id == projectId).Select(p => p.LastTaskNumber).SingleAsync(cancellationToken);
            var last = await db.Tasks.Where(t => t.ProjectId == projectId && t.StatusId == status.Id).MaxAsync(t => (string?)t.SortKey, cancellationToken);
            var now = time.GetUtcNow().UtcDateTime;
            var task = new TaskItem
            {
                ProjectId = projectId,
                Number = number,
                StatusId = status.Id,
                SortKey = SortKeys.Between(last, null),
                Title = title.Value!,
                Content = content.Value,
                AssigneeId = command.AssigneeId,
                AuthorId = currentUser.Id!.Value,
                StartDate = command.StartDate,
                DueDate = command.DueDate,
                CompletedAt = status.Category == TaskStatusCategory.Done ? now : null,
                CreatedAt = now,
            };
            db.Tasks.Add(task);
            db.TaskTags.AddRange(tagIds.Select(tagId => new TaskTag { ProjectId = projectId, TaskId = task.Id, TagId = tagId }));
            history.Add(task.Id, TaskHistoryFields.Created, null, null, now);
            await db.SaveChangesAsync(cancellationToken);
            return task.Id;
        }, cancellationToken);
        return created.Error is { } error ? error : await ViewAsync(created.Value, cancellationToken);
    }

    /// <summary>
    /// 제목, 본문, 담당자, 날짜를 바꾼다 (task.update). 읽은 뒤 다른 곳에서 고쳤으면 409 task_changed다.
    /// 본문은 고치기 전의 것을 통째로 이력에 남겨 되찾을 수 있게 한다.
    /// </summary>
    public async Task<ServiceResult<TaskView>> UpdateAsync(Guid taskId, UpdateTaskCommand command, CancellationToken cancellationToken)
    {
        var gate = await access.GateAsync(taskId, cancellationToken);
        if ((gate.Error ?? gate.Value!.CanDo(ProjectActions.TaskUpdate)) is { } denied)
        {
            return denied;
        }

        var projectId = gate.Value!.ProjectId;
        var updated = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var task = await db.Tasks.SingleOrDefaultAsync(t => t.Id == taskId, cancellationToken);
            if (Problem(task?.DeletedAt, exists: task is not null) is { } gone)
            {
                return gone;
            }

            if (task!.Version != command.Version)
            {
                return ServiceError.Conflict("task_changed");
            }

            var title = command.Title.HasValue ? Title(command.Title.Value) : task.Title;
            var content = command.Content.HasValue ? Content(command.Content.Value) : task.Content;
            var assigneeId = command.AssigneeId.HasValue ? command.AssigneeId.Value : task.AssigneeId;
            var startDate = command.StartDate.HasValue ? command.StartDate.Value : task.StartDate;
            var dueDate = command.DueDate.HasValue ? command.DueDate.Value : task.DueDate;
            if ((title.Error ?? content.Error ?? Dates(startDate, dueDate)) is { } problem)
            {
                return problem;
            }

            if (assigneeId != task.AssigneeId && assigneeId is { } newAssignee && await AssigneeProblemAsync(projectId, newAssignee, cancellationToken) is { } notMember)
            {
                return notMember;
            }

            var now = await NextChangeTimeAsync(taskId, cancellationToken);
            var changed = false;
            void Record(string field, string? before, string? after)
            {
                history.Add(taskId, field, before, after, now);
                changed = true;
            }

            if (title.Value != task.Title)
            {
                Record(TaskHistoryFields.Title, task.Title, title.Value);
            }

            if (content.Value != task.Content)
            {
                Record(TaskHistoryFields.Content, task.Content, null);
            }

            if (assigneeId != task.AssigneeId)
            {
                Record(TaskHistoryFields.Assignee, task.AssigneeId?.ToString(), assigneeId?.ToString());
            }

            if (startDate != task.StartDate)
            {
                Record(TaskHistoryFields.StartDate, Text(task.StartDate), Text(startDate));
            }

            if (dueDate != task.DueDate)
            {
                Record(TaskHistoryFields.DueDate, Text(task.DueDate), Text(dueDate));
            }

            if (!changed)
            {
                return false;
            }

            task.Title = title.Value!;
            task.Content = content.Value;
            task.AssigneeId = assigneeId;
            task.StartDate = startDate;
            task.DueDate = dueDate;
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return updated.Error is { } error ? error : await ViewAsync(taskId, cancellationToken);
    }

    /// <summary>
    /// 상태와 열 안의 순서를 옮긴다 (task.change_status). 상태가 바뀔 때만 이력을 남기고, 완료로 들어가고 나올 때 완료 시각을 적고 지운다.
    /// AfterTaskId의 작업이 그사이 다른 열로 갔거나 휴지통에 들어갔으면 409 task_position_stale이다 (화면을 새로 읽어야 한다).
    /// </summary>
    public async Task<ServiceResult<TaskRow>> MoveAsync(Guid taskId, MoveTaskCommand command, CancellationToken cancellationToken)
    {
        var gate = await access.GateAsync(taskId, cancellationToken);
        if ((gate.Error ?? gate.Value!.CanDo(ProjectActions.TaskChangeStatus)) is { } denied)
        {
            return denied;
        }

        if (command.AfterTaskId.HasValue && command.AfterTaskId.Value == taskId)
        {
            return ServiceError.BadRequest("invalid_request");
        }

        var projectId = gate.Value!.ProjectId;
        var moved = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var task = await db.Tasks.AsNoTracking()
                .Where(t => t.Id == taskId)
                .Select(t => new { t.StatusId, t.SortKey, t.CompletedAt, t.DeletedAt })
                .SingleOrDefaultAsync(cancellationToken);
            if (Problem(task?.DeletedAt, exists: task is not null) is { } gone)
            {
                return gone;
            }

            var statuses = await db.StatusesAsync(projectId, tracked: false, cancellationToken);
            if (statuses.Find(s => s.Id == command.StatusId) is not { } status)
            {
                return ServiceError.BadRequest("status_unknown");
            }

            var sameStatus = task!.StatusId == status.Id;
            if (sameStatus && !command.AfterTaskId.HasValue)
            {
                return false;
            }

            // 휴지통의 작업도 자리를 지키므로 이웃으로 친다. 그래야 키가 겹치지 않고, 복원하면 제자리로 돌아온다.
            var others = db.Tasks.Where(t => t.ProjectId == projectId && t.StatusId == status.Id && t.Id != taskId);
            string? before = null;
            string? after = null;
            if (!command.AfterTaskId.HasValue)
            {
                before = await others.MaxAsync(t => (string?)t.SortKey, cancellationToken);
            }
            else if (command.AfterTaskId.Value is { } anchor)
            {
                before = await others.Where(t => t.Id == anchor && t.DeletedAt == null).Select(t => t.SortKey).SingleOrDefaultAsync(cancellationToken);
                if (before is null)
                {
                    return ServiceError.Conflict("task_position_stale");
                }

                after = await others.Where(t => t.SortKey.CompareTo(before) > 0).MinAsync(t => (string?)t.SortKey, cancellationToken);
            }
            else
            {
                after = await others.MinAsync(t => (string?)t.SortKey, cancellationToken);
            }

            if (sameStatus
                && (before is null || string.CompareOrdinal(task.SortKey, before) > 0)
                && (after is null || string.CompareOrdinal(task.SortKey, after) < 0))
            {
                return false;
            }

            var sortKey = SortKeys.Between(before, after);
            if (sortKey.Length > SortKeys.MaxLength)
            {
                sortKey = await RenumberAsync(others, before, cancellationToken);
            }

            var now = time.GetUtcNow().UtcDateTime;
            DateTime? completedAt = status.Category == TaskStatusCategory.Done ? task.CompletedAt ?? now : null;
            await db.Tasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(
                s => s.SetProperty(t => t.StatusId, status.Id).SetProperty(t => t.SortKey, sortKey).SetProperty(t => t.CompletedAt, completedAt),
                cancellationToken);
            if (!sameStatus)
            {
                await db.TouchAsync(taskId, now, cancellationToken);
                history.Add(taskId, TaskHistoryFields.Status, TaskHistoryWriter.ValueOf(statuses.Single(s => s.Id == task.StatusId)), TaskHistoryWriter.ValueOf(status), now);
                await db.SaveChangesAsync(cancellationToken);
            }

            return true;
        }, cancellationToken);
        if (moved.Error is { } error)
        {
            return error;
        }

        return await db.TaskRowAsync(taskId, cancellationToken) is { } row ? row : ServiceError.NotFound("task_not_found");
    }

    /// <summary>태그를 붙인다 (task.update). 이미 붙어 있으면 아무것도 하지 않는다.</summary>
    public Task<ServiceError?> AddTagAsync(Guid taskId, Guid tagId, CancellationToken cancellationToken) =>
        ChangeTagAsync(taskId, tagId, add: true, cancellationToken);

    /// <summary>태그를 뗀다 (task.update). 붙어 있지 않으면 아무것도 하지 않는다.</summary>
    public Task<ServiceError?> RemoveTagAsync(Guid taskId, Guid tagId, CancellationToken cancellationToken) =>
        ChangeTagAsync(taskId, tagId, add: false, cancellationToken);

    private async Task<ServiceError?> ChangeTagAsync(Guid taskId, Guid tagId, bool add, CancellationToken cancellationToken)
    {
        var gate = await access.GateAsync(taskId, cancellationToken);
        if ((gate.Error ?? gate.Value!.CanDo(ProjectActions.TaskUpdate)) is { } denied)
        {
            return denied;
        }

        var projectId = gate.Value!.ProjectId;
        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var task = await db.Tasks.Where(t => t.Id == taskId).Select(t => new { t.DeletedAt }).SingleOrDefaultAsync(cancellationToken);
            if (Problem(task?.DeletedAt, exists: task is not null) is { } gone)
            {
                return gone;
            }

            var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == tagId, cancellationToken);
            if (tag is null)
            {
                return ServiceError.NotFound("tag_not_found");
            }

            var existing = await db.TaskTags.SingleOrDefaultAsync(tt => tt.TaskId == taskId && tt.TagId == tagId, cancellationToken);
            if (existing is not null == add)
            {
                return false;
            }

            var now = time.GetUtcNow().UtcDateTime;
            if (add)
            {
                db.TaskTags.Add(new TaskTag { ProjectId = projectId, TaskId = taskId, TagId = tagId });
                history.Add(taskId, TaskHistoryFields.TagAdded, null, TaskHistoryWriter.ValueOf(tag), now);
            }
            else
            {
                db.TaskTags.Remove(existing!);
                history.Add(taskId, TaskHistoryFields.TagRemoved, TaskHistoryWriter.ValueOf(tag), null, now);
            }

            await db.TouchAsync(taskId, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    private async Task<ServiceResult<TaskView>> ViewAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var row = await db.TaskRowAsync(taskId, cancellationToken);
        return row is null
            ? ServiceError.NotFound("task_not_found")
            : new TaskView(row, await db.Tasks.Where(t => t.Id == taskId).Select(t => t.Content).SingleOrDefaultAsync(cancellationToken));
    }

    /// <summary>
    /// 같은 자리에 계속 끼워 넣어 키가 너무 길어진 열의 키를 새로 매기고, before 바로 뒤의 자리를 비워 그 키를 돌려준다.
    /// 순서는 그대로다. 같은 자리에 수백 번 끼워 넣어야 일어난다.
    /// </summary>
    private async Task<string> RenumberAsync(IQueryable<TaskItem> others, string? before, CancellationToken cancellationToken)
    {
        var column = await others.OrderBy(t => t.SortKey).ThenBy(t => t.Id).Select(t => new { t.Id, t.SortKey }).ToListAsync(cancellationToken);
        var index = before is null ? 0 : column.FindLastIndex(t => string.CompareOrdinal(t.SortKey, before) <= 0) + 1;
        var sortKeys = SortKeys.Many(null, null, column.Count + 1);
        for (var i = 0; i < column.Count; i++)
        {
            var (id, sortKey) = (column[i].Id, sortKeys[i < index ? i : i + 1]);
            await db.Tasks.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.SortKey, sortKey), cancellationToken);
        }

        return sortKeys[index];
    }

    /// <summary>
    /// 이 작업의 마지막 이력보다 늦은 시각. 고친 뒤의 본문은 다음 본문 이력에서 가져오므로(TaskHistoryService), 서버 시계가 뒤로 가도 순서가 지켜지게 한다.
    /// PostgreSQL이 마이크로초까지만 저장하므로 그 단위로 맞춘다.
    /// </summary>
    private async Task<DateTime> NextChangeTimeAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var last = await db.TaskHistory.Where(h => h.TaskId == taskId).MaxAsync(h => (DateTime?)h.ChangedAt, cancellationToken);
        return last is { } previous && previous >= now ? previous.AddMicroseconds(1) : now;
    }

    /// <summary>담당자는 그 프로젝트의 살아 있는 구성원이어야 한다.</summary>
    private async Task<ServiceError?> AssigneeProblemAsync(Guid projectId, Guid userId, CancellationToken cancellationToken) =>
        await db.MemberProblemAsync(projectId, userId, alive: true, cancellationToken) is null ? null : ServiceError.BadRequest("task_assignee_not_member");

    /// <summary>권한을 본 뒤 잠그기 전에 영구 삭제되었거나 휴지통에 들어갔는가.</summary>
    internal static ServiceError? Problem(DateTime? deletedAt, bool exists) =>
        !exists ? ServiceError.NotFound("task_not_found") : deletedAt is not null ? ServiceError.Conflict("task_in_trash") : null;

    private static string? Text(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static ServiceResult<string> Title(string? title) => ProjectText.Validate(title, TaskRules.TitleMaxLength) switch
    {
        TextValidation.Empty => ServiceError.BadRequest("task_title_empty"),
        TextValidation.TooLong => ServiceError.BadRequest("task_title_too_long", new Dictionary<string, object> { ["max"] = TaskRules.TitleMaxLength }),
        _ => ProjectText.Clean(title!),
    };

    /// <summary>적은 그대로 저장한다 (Markdown은 앞뒤 공백과 줄바꿈에도 뜻이 있다). 비면 없음(null)이다.</summary>
    private static ServiceResult<string?> Content(string? content) => content switch
    {
        null or "" => new ServiceResult<string?>(null, null),
        { Length: > TaskRules.ContentMaxLength } => ServiceError.BadRequest("task_content_too_long", new Dictionary<string, object> { ["max"] = TaskRules.ContentMaxLength }),
        _ => content,
    };

    private static ServiceError? Dates(DateOnly? start, DateOnly? due) => start > due ? ServiceError.BadRequest("task_dates_invalid") : null;
}
