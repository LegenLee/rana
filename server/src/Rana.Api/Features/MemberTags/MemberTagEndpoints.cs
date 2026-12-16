using Rana.Api.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.MemberTags;

/// <summary>프로젝트 구성원 태그와 그 붙이기. HTTP 요청을 받아 MemberTagService를 부르고 결과를 응답으로 바꾸기만 한다.</summary>
public static class MemberTagEndpoints
{
    public static RouteGroupBuilder MapMemberTagEndpoints(this RouteGroupBuilder api)
    {
        var tags = api.MapGroup("/projects/{id:guid}/member-tags")
            .WithTags("Projects")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        tags.MapGet("", async (Guid id, MemberTagService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.ListAsync(id, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new MemberTagListResponse([.. result.Value!.Select(MemberTagResponse.From)]));
        });

        tags.MapPost("", async (Guid id, CreateMemberTagRequest request, MemberTagService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(id, new CreateMemberTagCommand(request.Name, request.Color), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/projects/{id}/member-tags/{result.Value!.Id}", MemberTagResponse.From(result.Value));
        });

        tags.MapPatch("/{tagId:guid}", async (Guid id, Guid tagId, UpdateMemberTagRequest request, MemberTagService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.UpdateAsync(id, tagId, new UpdateMemberTagCommand(request.Name, request.Color), ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(MemberTagResponse.From(result.Value!));
        });

        tags.MapDelete("/{tagId:guid}", async (Guid id, Guid tagId, MemberTagService service, Localizer localizer, CancellationToken ct) =>
            await service.DeleteAsync(id, tagId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        var assignments = api.MapGroup("/projects/{id:guid}/members/{userId:guid}/member-tags")
            .WithTags("Projects")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        assignments.MapPost("/{tagId:guid}", async (Guid id, Guid userId, Guid tagId, MemberTagService service, Localizer localizer, CancellationToken ct) =>
            await service.AssignAsync(id, userId, tagId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        assignments.MapDelete("/{tagId:guid}", async (Guid id, Guid userId, Guid tagId, MemberTagService service, Localizer localizer, CancellationToken ct) =>
            await service.UnassignAsync(id, userId, tagId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        return api;
    }
}
