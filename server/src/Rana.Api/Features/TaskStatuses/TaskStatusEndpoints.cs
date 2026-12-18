using Rana.Api.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.TaskStatuses;

/// <summary>작업 상태. HTTP 요청을 받아 TaskStatusService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class TaskStatusEndpoints
{
    public static RouteGroupBuilder MapTaskStatusEndpoints(this RouteGroupBuilder api)
    {
        var statuses = api.MapGroup("/projects/{id:guid}/statuses")
            .WithTags("Tasks")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        statuses.MapGet("", async (Guid id, TaskStatusService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.ListAsync(id, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new TaskStatusListResponse([.. result.Value!.Select(TaskStatusResponse.From)]));
        });

        statuses.MapPost("", async (Guid id, CreateStatusRequest request, TaskStatusService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(id, new CreateStatusCommand(request.Name, request.Category, request.Color), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/projects/{id}/statuses/{result.Value!.Id}", TaskStatusResponse.From(result.Value));
        });

        statuses.MapPatch("/{statusId:guid}", async (Guid id, Guid statusId, UpdateStatusRequest request, TaskStatusService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.UpdateAsync(id, statusId, new UpdateStatusCommand(request.Name, request.Color, request.Category), ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(TaskStatusResponse.From(result.Value!));
        });

        statuses.MapPut("/{statusId:guid}/position", async (Guid id, Guid statusId, MoveStatusRequest request, TaskStatusService service, Localizer localizer, CancellationToken ct) =>
            await service.MoveAsync(id, statusId, request.AfterStatusId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        // 작업이 있으면 moveTo(옮길 상태)나 trashTasks=true(작업을 휴지통으로) 가운데 하나를 골라야 한다.
        statuses.MapDelete("/{statusId:guid}", async (Guid id, Guid statusId, Guid? moveTo, bool? trashTasks, TaskStatusService service, Localizer localizer, CancellationToken ct) =>
            await service.DeleteAsync(id, statusId, new DeleteStatusCommand(moveTo, trashTasks ?? false), ct) is { } error
                ? ApiProblems.From(error, localizer)
                : Results.NoContent());

        return api;
    }
}
