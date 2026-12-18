using Rana.Api.Auth;
using Rana.Api.Localization;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>
/// 작업, 그 휴지통과 이력. HTTP 요청을 받아 서비스를 부르고 결과를 응답으로 바꾸기만 한다.
/// 목록과 만들기는 프로젝트 아래에, 작업 하나를 다루는 것은 /tasks 아래에 둔다. 작업 번호(RANA-123)로는 읽기만 되고,
/// 바꾸는 요청은 id로만 받는다 (프로젝트를 영구 삭제하면 그 키를 다른 프로젝트가 다시 쓸 수 있어, 옛 번호가 다른 작업을 가리킬 수 있다).
/// </summary>
public static class TaskEndpoints
{
    public static RouteGroupBuilder MapTaskEndpoints(this RouteGroupBuilder api)
    {
        var projectTasks = api.MapGroup("/projects/{id:guid}/tasks")
            .WithTags("Tasks")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        projectTasks.MapGet("", async (
            Guid id,
            Guid? statusId,
            string? category,
            Guid? assigneeId,
            bool? unassigned,
            Guid? tagId,
            string? search,
            bool? trashed,
            int? limit,
            int? offset,
            TaskService service,
            Localizer localizer,
            CancellationToken ct) =>
        {
            var query = new TaskQuery(
                statusId,
                Category(category),
                assigneeId,
                unassigned ?? false,
                tagId,
                search,
                trashed ?? false,
                limit ?? TaskQuery.DefaultLimit,
                offset ?? 0);
            if (query is not { Limit: >= 1 and <= TaskQuery.MaxLimit, Offset: >= 0 }
                || (category is not null && query.Category is null)
                || (query.AssigneeId is not null && query.Unassigned))
            {
                return ApiProblems.From(ServiceError.BadRequest("invalid_request"), localizer);
            }

            var result = await service.ListAsync(id, query, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new TaskListResponse([.. result.Value!.Tasks.Select(TaskResponse.From)], result.Value.Total));
        });

        projectTasks.MapPost("", async (Guid id, CreateTaskRequest request, TaskService service, Localizer localizer, CancellationToken ct) =>
        {
            var command = new CreateTaskCommand(request.Title, request.Content, request.StatusId, request.AssigneeId, request.StartDate, request.DueDate, request.TagIds);
            var result = await service.CreateAsync(id, command, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/tasks/{result.Value!.Task.Id}", TaskDetailResponse.From(result.Value));
        });

        var tasks = api.MapGroup("/tasks")
            .WithTags("Tasks")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        tasks.MapGet("/{taskId:guid}", async (Guid taskId, TaskService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.GetAsync(taskId, ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(TaskDetailResponse.From(result.Value!));
        });

        tasks.MapGet("/by-number/{number}", async (string number, TaskService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.GetByNumberAsync(number, ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(TaskDetailResponse.From(result.Value!));
        });

        tasks.MapPatch("/{taskId:guid}", async (Guid taskId, UpdateTaskRequest request, TaskService service, Localizer localizer, CancellationToken ct) =>
        {
            if (request.StatusId.HasValue || request.TagIds.HasValue)
            {
                var field = request.StatusId.HasValue ? "statusId" : "tagIds";
                return ApiProblems.From(ServiceError.BadRequest("task_field_not_editable", new Dictionary<string, object> { ["field"] = field }), localizer);
            }

            var command = new UpdateTaskCommand(request.Version, request.Title, request.Content, request.AssigneeId, request.StartDate, request.DueDate);
            var result = await service.UpdateAsync(taskId, command, ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(TaskDetailResponse.From(result.Value!));
        });

        tasks.MapPut("/{taskId:guid}/position", async (Guid taskId, MoveTaskRequest request, TaskService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.MoveAsync(taskId, new MoveTaskCommand(request.StatusId, request.AfterTaskId), ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(TaskResponse.From(result.Value!));
        });

        tasks.MapPost("/{taskId:guid}/tags/{tagId:guid}", async (Guid taskId, Guid tagId, TaskService service, Localizer localizer, CancellationToken ct) =>
            await service.AddTagAsync(taskId, tagId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        tasks.MapDelete("/{taskId:guid}/tags/{tagId:guid}", async (Guid taskId, Guid tagId, TaskService service, Localizer localizer, CancellationToken ct) =>
            await service.RemoveTagAsync(taskId, tagId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        tasks.MapDelete("/{taskId:guid}", async (Guid taskId, TaskTrashService service, Localizer localizer, CancellationToken ct) =>
            await service.TrashAsync(taskId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        tasks.MapPost("/{taskId:guid}/restore", async (Guid taskId, TaskTrashService service, Localizer localizer, CancellationToken ct) =>
            await service.RestoreAsync(taskId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        tasks.MapDelete("/{taskId:guid}/permanent", async (Guid taskId, TaskTrashService service, Localizer localizer, CancellationToken ct) =>
            await service.PurgeAsync(taskId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        tasks.MapGet("/{taskId:guid}/history", async (Guid taskId, Guid? before, int? limit, TaskHistoryService service, Localizer localizer, CancellationToken ct) =>
        {
            var query = new TaskHistoryQuery(before, limit ?? TaskHistoryQuery.DefaultLimit);
            if (query is not { Limit: >= 1 and <= TaskHistoryQuery.MaxLimit })
            {
                return ApiProblems.From(ServiceError.BadRequest("invalid_request"), localizer);
            }

            var result = await service.ListAsync(taskId, query, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new TaskHistoryListResponse([.. result.Value!.Select(TaskHistoryResponse.From)]));
        });

        tasks.MapGet("/{taskId:guid}/history/{historyId:guid}", async (Guid taskId, Guid historyId, TaskHistoryService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.GetAsync(taskId, historyId, ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(TaskHistoryResponse.From(result.Value!));
        });

        return api;
    }

    /// <summary>질의 문자열의 열거형은 JSON과 달리 C#의 이름으로만 읽히므로, 응답과 같은 snake_case로 직접 맞춘다. 모르는 값이면 null이다.</summary>
    private static TaskStatusCategory? Category(string? text)
    {
        foreach (var category in Enum.GetValues<TaskStatusCategory>())
        {
            if (EnumNames.ToSnakeCase(category.ToString()) == text)
            {
                return category;
            }
        }

        return null;
    }
}
