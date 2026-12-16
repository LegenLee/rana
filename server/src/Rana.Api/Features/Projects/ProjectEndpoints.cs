using Rana.Api.Auth;
using Rana.Api.Localization;
using Rana.Core.Permissions;

namespace Rana.Api.Features.Projects;

/// <summary>프로젝트와 그 휴지통, 소유권. HTTP 요청을 받아 ProjectService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class ProjectEndpoints
{
    public static RouteGroupBuilder MapProjectEndpoints(this RouteGroupBuilder api)
    {
        var projects = api.MapGroup("/projects")
            .WithTags("Projects")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        projects.MapPost("", async (CreateProjectRequest request, ProjectService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(new CreateProjectCommand(request.Key, request.Name, request.Description), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/projects/{result.Value!.Project.Id}", ProjectDetailResponse.From(result.Value));
        }).RequireAction(SystemActions.ProjectCreate);

        projects.MapGet("", async (bool? trashed, ProjectService service, CancellationToken ct) =>
            Results.Ok(new ProjectListResponse([.. (await service.ListMineAsync(trashed ?? false, ct)).Select(ProjectResponse.From)])));

        projects.MapGet("/{id:guid}", async (Guid id, ProjectService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.GetAsync(id, ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(ProjectDetailResponse.From(result.Value!));
        });

        projects.MapPatch("/{id:guid}", async (Guid id, UpdateProjectRequest request, ProjectService service, Localizer localizer, CancellationToken ct) =>
        {
            if (request.Key.HasValue)
            {
                return ApiProblems.From(ServiceError.BadRequest("project_key_not_editable"), localizer);
            }

            var result = await service.UpdateAsync(id, new UpdateProjectCommand(request.Name, request.Description), ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(ProjectDetailResponse.From(result.Value!));
        });

        projects.MapDelete("/{id:guid}", async (Guid id, ProjectService service, Localizer localizer, CancellationToken ct) =>
            await service.TrashAsync(id, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        projects.MapPost("/{id:guid}/restore", async (Guid id, ProjectService service, Localizer localizer, CancellationToken ct) =>
            await service.RestoreAsync(id, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        projects.MapDelete("/{id:guid}/permanent", async (Guid id, ProjectService service, Localizer localizer, CancellationToken ct) =>
            await service.PurgeAsync(id, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        projects.MapPut("/{id:guid}/owner", async (Guid id, TransferOwnerRequest request, ProjectService service, Localizer localizer, CancellationToken ct) =>
            await service.TransferOwnerAsync(id, request.UserId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        var admin = api.MapGroup("/admin/projects")
            .WithTags("Admin")
            .RequireAuthorization(Policies.Admin)
            .RequireCsrf()
            .RequirePasswordChanged();

        admin.MapGet("", async (string? search, bool? trashed, int? limit, int? offset, ProjectService service, Localizer localizer, CancellationToken ct) =>
        {
            var query = new ProjectQuery(search, trashed, limit ?? ProjectQuery.DefaultLimit, offset ?? 0);
            if (query is not { Limit: >= 1 and <= ProjectQuery.MaxLimit, Offset: >= 0 })
            {
                return ApiProblems.From(ServiceError.BadRequest("invalid_request"), localizer);
            }

            var page = await service.AdminListAsync(query, ct);
            return Results.Ok(new AdminProjectListResponse([.. page.Projects.Select(ProjectResponse.From)], page.Total));
        });

        return api;
    }
}
