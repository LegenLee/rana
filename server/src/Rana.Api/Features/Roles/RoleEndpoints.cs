using Rana.Api.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.Roles;

/// <summary>시스템 역할 관리와 배정 (관리자 전용). HTTP 요청을 받아 RoleService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class RoleEndpoints
{
    public static RouteGroupBuilder MapRoleEndpoints(this RouteGroupBuilder api)
    {
        var roles = api.MapGroup("/admin/roles")
            .WithTags("Admin")
            .RequireAuthorization(Policies.Admin)
            .RequireCsrf()
            .RequirePasswordChanged();

        roles.MapGet("", async (RoleService service, CancellationToken ct) =>
            Results.Ok(new RoleListResponse([.. (await service.ListAsync(ct)).Select(RoleResponse.From)])));

        roles.MapGet("/{id:guid}", async (Guid id, RoleService service, Localizer localizer, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } role
                ? Results.Ok(RoleResponse.From(role))
                : ApiProblems.From(ServiceError.NotFound("role_not_found"), localizer));

        roles.MapPost("", async (CreateRoleRequest request, RoleService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(new CreateRoleCommand(request.Name, request.Description, request.Actions), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/admin/roles/{result.Value!.Id}", RoleResponse.From(result.Value));
        });

        roles.MapPatch("/{id:guid}", async (Guid id, UpdateRoleRequest request, RoleService service, Localizer localizer, CancellationToken ct) =>
        {
            if (request.IsDefault.HasValue)
            {
                return ApiProblems.From(ServiceError.BadRequest("role_default_not_editable"), localizer);
            }

            var result = await service.UpdateAsync(id, new UpdateRoleCommand(request.Name, request.Description, request.Actions, request.Version), ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(RoleResponse.From(result.Value!));
        });

        roles.MapDelete("/{id:guid}", async (Guid id, RoleService service, Localizer localizer, CancellationToken ct) =>
            (await service.DeleteAsync(id, ct)).Error is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        roles.MapPost("/{id:guid}/default", async (Guid id, RoleService service, Localizer localizer, CancellationToken ct) =>
            (await service.SetDefaultAsync(id, ct)).Error is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        var assignments = api.MapGroup("/admin/users/{id:guid}/roles")
            .WithTags("Admin")
            .RequireAuthorization(Policies.Admin)
            .RequireCsrf()
            .RequirePasswordChanged();

        assignments.MapPost("/{roleId:guid}", async (Guid id, Guid roleId, RoleService service, Localizer localizer, CancellationToken ct) =>
            await service.AssignAsync(id, roleId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        assignments.MapDelete("/{roleId:guid}", async (Guid id, Guid roleId, RoleService service, Localizer localizer, CancellationToken ct) =>
            await service.UnassignAsync(id, roleId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        return api;
    }
}
