using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Projects;
using Rana.Api.Features.Tasks;
using Rana.Api.Json;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.TaskStatuses;

/// <summary>색은 생략하거나 null이면 없음이다.</summary>
public sealed record CreateStatusCommand(string? Name, TaskStatusCategory Category, string? Color);

/// <summary>보낸 것만 바꾼다. 색에 null을 보내면 지운다.</summary>
public sealed record UpdateStatusCommand(Optional<string?> Name, Optional<string?> Color, Optional<TaskStatusCategory> Category);

/// <summary>작업이 있는 상태를 지울 때 그 작업을 어떻게 할지. 둘 중 하나만 고른다.</summary>
public sealed record DeleteStatusCommand(Guid? MoveTo, bool TrashTasks);

/// <summary>
/// 작업 상태 (기획 문서 2026-12-16 결정). 읽기는 구성원 누구나, 나머지는 status.manage 동작이다. HTTP는 모른다.
/// <list type="bullet">
/// <item>완료 분류의 상태는 프로젝트마다 늘 하나다. 이름, 색, 순서만 바꿀 수 있고, 분류를 바꾸거나 지울 수 없다.</item>
/// <item>완료가 아닌 상태는 적어도 하나 남는다 (새 작업과 복원한 작업이 들어갈 곳).</item>
/// <item>바꾸는 일은 모두 프로젝트를 잠그고 하므로(ProjectLock), 읽은 목록은 저장할 때까지 그대로다. 이름의 유니크 인덱스는 마지막 방어다.</item>
/// </list>
/// 상태 목록은 프로젝트 설정이라 감사 기록에 남기고, 상태를 지우며 옮겨진 작업은 작업마다 이력에 남긴다.
/// </summary>
public sealed class TaskStatusService(RanaDbContext db, PermissionService permissions, AuditWriter audit, TaskHistoryWriter history, TimeProvider time)
{
    /// <summary>칸반 열 순서대로다.</summary>
    public async Task<ServiceResult<List<TaskItemStatus>>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        return gate.CanRead() is { } problem ? problem : await db.StatusesAsync(projectId, tracked: false, cancellationToken);
    }

    /// <summary>완료 상태 바로 앞에 넣는다.</summary>
    public async Task<ServiceResult<TaskItemStatus>> CreateAsync(Guid projectId, CreateStatusCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.StatusManage) is { } denied)
        {
            return denied;
        }

        var (name, color) = (Name(command.Name), ColorInput.Parse(command.Color));
        if ((name.Error ?? color.Error ?? Category(command.Category)) is { } problem)
        {
            return problem;
        }

        return await db.WithProjectLockAsync<TaskItemStatus>(projectId, async () =>
        {
            var statuses = await db.StatusesAsync(projectId, tracked: true, cancellationToken);
            var normalizedName = ProjectText.Normalize(name.Value!);
            if (statuses.Any(s => s.NormalizedName == normalizedName))
            {
                return ServiceError.Conflict("status_name_taken");
            }

            var status = new TaskItemStatus
            {
                ProjectId = projectId,
                Name = name.Value!,
                NormalizedName = normalizedName,
                Category = command.Category,
                Color = color.Value,
                SortKey = "",
            };
            var done = statuses.FindIndex(s => s.Category == TaskStatusCategory.Done);
            Place(statuses, status, done < 0 ? statuses.Count : done);
            db.TaskStatuses.Add(status);
            var key = await db.KeyOfAsync(projectId, cancellationToken);
            audit.Add(new AuditEntry(
                AuditEvents.StatusCreated,
                AuditTargets.Status,
                status.Id,
                new { key, name = status.Name, category = EnumNames.ToSnakeCase(status.Category.ToString()), color = status.Color },
                ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return status;
        }, cancellationToken);
    }

    /// <summary>이름, 색, 분류를 바꾼다. 바뀐 필드마다 전과 후를 남기고, 바뀐 것이 없으면 저장하지도 기록하지도 않는다.</summary>
    public async Task<ServiceResult<TaskItemStatus>> UpdateAsync(Guid projectId, Guid statusId, UpdateStatusCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.StatusManage) is { } denied)
        {
            return denied;
        }

        return await db.WithProjectLockAsync<TaskItemStatus>(projectId, async () =>
        {
            var statuses = await db.StatusesAsync(projectId, tracked: true, cancellationToken);
            if (statuses.Find(s => s.Id == statusId) is not { } status)
            {
                return ServiceError.NotFound("status_not_found");
            }

            var name = command.Name.HasValue ? Name(command.Name.Value) : status.Name;
            var color = command.Color.HasValue ? ColorInput.Parse(command.Color.Value) : status.Color;
            var category = command.Category.HasValue ? command.Category.Value : status.Category;
            if ((name.Error ?? color.Error) is { } problem)
            {
                return problem;
            }

            if (category != status.Category && (status.Category == TaskStatusCategory.Done ? ServiceError.Conflict("status_done_fixed") : Category(category)) is { } fixedCategory)
            {
                return fixedCategory;
            }

            var normalizedName = ProjectText.Normalize(name.Value!);
            if (statuses.Any(s => s.Id != statusId && s.NormalizedName == normalizedName))
            {
                return ServiceError.Conflict("status_name_taken");
            }

            var changes = new Dictionary<string, object>();
            if (name.Value != status.Name)
            {
                changes["name"] = new { before = status.Name, after = name.Value };
            }

            if (color.Value != status.Color)
            {
                changes["color"] = new { before = status.Color, after = color.Value };
            }

            if (category != status.Category)
            {
                changes["category"] = new { before = EnumNames.ToSnakeCase(status.Category.ToString()), after = EnumNames.ToSnakeCase(category.ToString()) };
            }

            if (changes.Count == 0)
            {
                return status;
            }

            status.Name = name.Value!;
            status.NormalizedName = normalizedName;
            status.Color = color.Value;
            status.Category = category;
            await SaveUpdateAsync(projectId, status, changes, cancellationToken);
            return status;
        }, cancellationToken);
    }

    /// <summary>afterStatusId의 바로 뒤로 옮긴다 (null이면 맨 앞). 이미 그 자리면 바꾸지도 기록하지도 않는다. 기록에는 앞에서부터의 자리(0부터)를 남긴다.</summary>
    public async Task<ServiceError?> MoveAsync(Guid projectId, Guid statusId, Guid? afterStatusId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.StatusManage) is { } denied)
        {
            return denied;
        }

        if (afterStatusId == statusId)
        {
            return ServiceError.BadRequest("invalid_request");
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var statuses = await db.StatusesAsync(projectId, tracked: true, cancellationToken);
            var before = statuses.FindIndex(s => s.Id == statusId);
            if (before < 0)
            {
                return ServiceError.NotFound("status_not_found");
            }

            var status = statuses[before];
            statuses.RemoveAt(before);
            var after = 0;
            if (afterStatusId is { } anchor)
            {
                after = statuses.FindIndex(s => s.Id == anchor) + 1;
                if (after == 0)
                {
                    return ServiceError.BadRequest("status_unknown");
                }
            }

            if (after == before)
            {
                return false;
            }

            Place(statuses, status, after);
            await SaveUpdateAsync(projectId, status, new Dictionary<string, object> { ["position"] = new { before, after } }, cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>
    /// 상태를 지운다. 작업이 있으면 다른 상태로 옮기거나(MoveTo, task.change_status도 있어야 한다) 휴지통으로 보내야 하고(TrashTasks, task.delete도 있어야 한다),
    /// 고르지 않으면 409 status_in_use다. status.manage만으로 되면 작업을 지울 권한이 없는 사람이 상태를 지워 작업까지 치울 수 있기 때문이다.
    /// 휴지통으로 보낸 작업과 이미 휴지통에 있던 작업은 기본 상태(TaskRules.DefaultStatus)로 돌려 두어, 복원하면 그리로 돌아온다.
    /// 작업 옮기기, 작업마다의 이력, 상태 지우기, 감사 기록을 한 트랜잭션으로 묶는다.
    /// </summary>
    public async Task<ServiceError?> DeleteAsync(Guid projectId, Guid statusId, DeleteStatusCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if ((gate.CanDo(ProjectActions.StatusManage)
            ?? (command.MoveTo is null ? null : gate.CanDo(ProjectActions.TaskChangeStatus))
            ?? (command.TrashTasks ? gate.CanDo(ProjectActions.TaskDelete) : null)) is { } denied)
        {
            return denied;
        }

        if (command.MoveTo == statusId || (command.MoveTo is not null && command.TrashTasks))
        {
            return ServiceError.BadRequest("invalid_request");
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var statuses = await db.StatusesAsync(projectId, tracked: true, cancellationToken);
            if (statuses.Find(s => s.Id == statusId) is not { } status)
            {
                return ServiceError.NotFound("status_not_found");
            }

            if (status.Category == TaskStatusCategory.Done)
            {
                return ServiceError.Conflict("status_done_fixed");
            }

            statuses.Remove(status);
            if (statuses.All(s => s.Category == TaskStatusCategory.Done))
            {
                return ServiceError.Conflict("status_last_open");
            }

            var target = command.MoveTo is { } moveTo ? statuses.Find(s => s.Id == moveTo) : null;
            if (command.MoveTo is not null && target is null)
            {
                return ServiceError.BadRequest("status_unknown");
            }

            var tasks = await db.Tasks
                .Where(t => t.ProjectId == projectId && t.StatusId == statusId)
                .OrderBy(t => t.SortKey).ThenBy(t => t.Id)
                .Select(t => new { t.Id, InTrash = t.DeletedAt != null })
                .ToListAsync(cancellationToken);
            var living = tasks.Where(t => !t.InTrash).Select(t => t.Id).ToList();
            if (living.Count > 0 && target is null && !command.TrashTasks)
            {
                return ServiceError.Conflict("status_in_use", new Dictionary<string, object> { ["count"] = living.Count });
            }

            var now = time.GetUtcNow().UtcDateTime;
            var fallback = TaskRules.DefaultStatus(statuses);
            if (target is not null)
            {
                await MoveTasksAsync(living, status, target, trash: false, now, cancellationToken);
                await MoveTasksAsync([.. tasks.Where(t => t.InTrash).Select(t => t.Id)], status, fallback, trash: false, now, cancellationToken);
            }
            else
            {
                await MoveTasksAsync([.. tasks.Where(t => t.InTrash).Select(t => t.Id)], status, fallback, trash: false, now, cancellationToken);
                await MoveTasksAsync(living, status, fallback, trash: true, now, cancellationToken);
            }

            db.TaskStatuses.Remove(status);
            var key = await db.KeyOfAsync(projectId, cancellationToken);
            audit.Add(new AuditEntry(
                AuditEvents.StatusDeleted,
                AuditTargets.Status,
                status.Id,
                new
                {
                    key,
                    name = status.Name,
                    category = EnumNames.ToSnakeCase(status.Category.ToString()),
                    movedTo = target?.Name,
                    movedTasks = target is null ? 0 : living.Count,
                    trashedTasks = target is null ? living.Count : 0,
                },
                ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>
    /// 작업들을 to의 맨 아래로, 받은 순서대로 옮긴다. trash면 휴지통으로도 보낸다. 이력은 더하기만 하고 저장은 부르는 쪽이 한다.
    /// 정렬 키가 작업마다 다르므로 문장도 작업마다 하나다 (상태 지우기는 드물다).
    /// </summary>
    private async Task MoveTasksAsync(IReadOnlyList<Guid> taskIds, TaskItemStatus from, TaskItemStatus to, bool trash, DateTime now, CancellationToken cancellationToken)
    {
        if (taskIds.Count == 0)
        {
            return;
        }

        var last = await db.Tasks.Where(t => t.ProjectId == to.ProjectId && t.StatusId == to.Id).MaxAsync(t => (string?)t.SortKey, cancellationToken);
        var sortKeys = SortKeys.Many(last, null, taskIds.Count);
        DateTime? completedAt = to.Category == TaskStatusCategory.Done ? now : null;
        for (var i = 0; i < taskIds.Count; i++)
        {
            var (taskId, sortKey) = (taskIds[i], sortKeys[i]);
            await db.Tasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(
                s => s
                    .SetProperty(t => t.StatusId, to.Id)
                    .SetProperty(t => t.SortKey, sortKey)
                    .SetProperty(t => t.CompletedAt, completedAt)
                    .SetProperty(t => t.DeletedAt, t => trash ? now : t.DeletedAt)
                    .SetProperty(t => t.UpdatedAt, now),
                cancellationToken);
            history.Add(taskId, TaskHistoryFields.Status, TaskHistoryWriter.ValueOf(from), TaskHistoryWriter.ValueOf(to), now, TaskHistoryCauses.StatusDeleted);
            if (trash)
            {
                history.Add(taskId, TaskHistoryFields.Trashed, null, null, now, TaskHistoryCauses.StatusDeleted);
            }
        }
    }

    private async Task SaveUpdateAsync(Guid projectId, TaskItemStatus status, Dictionary<string, object> changes, CancellationToken cancellationToken)
    {
        var key = await db.KeyOfAsync(projectId, cancellationToken);
        audit.Add(new AuditEntry(AuditEvents.StatusUpdated, AuditTargets.Status, status.Id, new { key, name = status.Name, changes }, ProjectId: projectId));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>statuses의 index 자리에 넣고 정렬 키를 매긴다. 같은 자리에 계속 끼워 넣어 키가 너무 길어지면 모두 새로 매긴다.</summary>
    private static void Place(List<TaskItemStatus> statuses, TaskItemStatus status, int index)
    {
        var sortKey = SortKeys.Between(index == 0 ? null : statuses[index - 1].SortKey, index == statuses.Count ? null : statuses[index].SortKey);
        statuses.Insert(index, status);
        if (sortKey.Length <= SortKeys.MaxLength)
        {
            status.SortKey = sortKey;
            return;
        }

        var sortKeys = SortKeys.Many(null, null, statuses.Count);
        for (var i = 0; i < statuses.Count; i++)
        {
            statuses[i].SortKey = sortKeys[i];
        }
    }

    private static ServiceResult<string> Name(string? name) => ProjectText.Validate(name, TaskRules.NameMaxLength) switch
    {
        TextValidation.Empty => ServiceError.BadRequest("status_name_empty"),
        TextValidation.TooLong => ServiceError.BadRequest("status_name_too_long", new Dictionary<string, object> { ["max"] = TaskRules.NameMaxLength }),
        _ => ProjectText.Clean(name!),
    };

    /// <summary>완료 분류는 이미 있는 하나뿐이다. JSON은 이름 없는 숫자도 열거형으로 읽으므로 정의한 값인지도 본다.</summary>
    private static ServiceError? Category(TaskStatusCategory category) => category switch
    {
        TaskStatusCategory.Todo or TaskStatusCategory.InProgress => null,
        TaskStatusCategory.Done => ServiceError.Conflict("status_done_exists"),
        _ => ServiceError.BadRequest("invalid_request"),
    };
}
