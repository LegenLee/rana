using Rana.Api.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.ProjectMembers;

/// <summary>구성원, 프로젝트 관리자, 프로젝트 역할 배정. HTTP 요청을 받아 ProjectMemberService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class ProjectMemberEndpoints
{
    public static RouteGroupBuilder MapProjectMemberEndpoints(this RouteGroupBuilder api)
    {
        var members = api.MapGroup("/projects/{id:guid}/members")
            .WithTags("Projects")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        members.MapGet("", async (Guid id, ProjectMemberService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.ListAsync(id, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new ProjectMemberListResponse([.. result.Value!.Select(ProjectMemberResponse.From)]));
        });

        members.MapPost("", async (Guid id, AddMemberRequest request, ProjectMemberService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.AddAsync(id, new AddMemberCommand(request.UserId, request.RoleIds, request.IsProjectAdmin), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/projects/{id}/members/{request.UserId}", ProjectMemberResponse.From(result.Value!));
        });

        members.MapDelete("/{userId:guid}", async (Guid id, Guid userId, ProjectMemberService service, Localizer localizer, CancellationToken ct) =>
            await service.RemoveAsync(id, userId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        members.MapPut("/{userId:guid}/admin", async (Guid id, Guid userId, ProjectMemberService service, Localizer localizer, CancellationToken ct) =>
            await service.SetProjectAdminAsync(id, userId, true, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        members.MapDelete("/{userId:guid}/admin", async (Guid id, Guid userId, ProjectMemberService service, Localizer localizer, CancellationToken ct) =>
            await service.SetProjectAdminAsync(id, userId, false, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        members.MapPost("/{userId:guid}/roles/{roleId:guid}", async (Guid id, Guid userId, Guid roleId, ProjectMemberService service, Localizer localizer, CancellationToken ct) =>
            await service.AssignRoleAsync(id, userId, roleId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        members.MapDelete("/{userId:guid}/roles/{roleId:guid}", async (Guid id, Guid userId, Guid roleId, ProjectMemberService service, Localizer localizer, CancellationToken ct) =>
            await service.UnassignRoleAsync(id, userId, roleId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        return api;
    }
}
