using Rana.Api.Auth;
using Rana.Api.Features.Roles;
using Rana.Api.Localization;

namespace Rana.Api.Features.ProjectRoles;

/// <summary>프로젝트 역할. HTTP 요청을 받아 ProjectRoleService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class ProjectRoleEndpoints
{
    public static RouteGroupBuilder MapProjectRoleEndpoints(this RouteGroupBuilder api)
    {
        var roles = api.MapGroup("/projects/{id:guid}/roles")
            .WithTags("Projects")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        roles.MapGet("", async (Guid id, ProjectRoleService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.ListAsync(id, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new ProjectRoleListResponse([.. result.Value!.Select(ProjectRoleResponse.From)]));
        });

        roles.MapGet("/{roleId:guid}", async (Guid id, Guid roleId, ProjectRoleService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.GetAsync(id, roleId, ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(ProjectRoleResponse.From(result.Value!));
        });

        roles.MapPost("", async (Guid id, CreateProjectRoleRequest request, ProjectRoleService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(id, new CreateRoleCommand(request.Name, request.Description, request.Actions), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/projects/{id}/roles/{result.Value!.Id}", ProjectRoleResponse.From(result.Value));
        });

        roles.MapPatch("/{roleId:guid}", async (Guid id, Guid roleId, UpdateProjectRoleRequest request, ProjectRoleService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.UpdateAsync(id, roleId, new UpdateRoleCommand(request.Name, request.Description, request.Actions, request.Version), ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(ProjectRoleResponse.From(result.Value!));
        });

        roles.MapDelete("/{roleId:guid}", async (Guid id, Guid roleId, ProjectRoleService service, Localizer localizer, CancellationToken ct) =>
            await service.DeleteAsync(id, roleId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        return api;
    }
}
