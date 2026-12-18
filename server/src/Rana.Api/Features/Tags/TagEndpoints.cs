using Rana.Api.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.Tags;

/// <summary>작업 태그 목록. HTTP 요청을 받아 TagService를 부르고 결과를 응답으로 바꾸기만 한다. 작업에 붙이고 떼기는 TaskEndpoints에 있다.</summary>
public static class TagEndpoints
{
    public static RouteGroupBuilder MapTagEndpoints(this RouteGroupBuilder api)
    {
        var tags = api.MapGroup("/projects/{id:guid}/tags")
            .WithTags("Tasks")
            .RequireAuthorization()
            .RequireCsrf()
            .RequirePasswordChanged();

        tags.MapGet("", async (Guid id, TagService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.ListAsync(id, ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Ok(new TagListResponse([.. result.Value!.Select(TagResponse.From)]));
        });

        tags.MapPost("", async (Guid id, CreateTagRequest request, TagService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(id, new CreateTagCommand(request.Name, request.Color), ct);
            return result.Error is { } error
                ? ApiProblems.From(error, localizer)
                : Results.Created($"/api/v1/projects/{id}/tags/{result.Value!.Id}", TagResponse.From(result.Value));
        });

        tags.MapPatch("/{tagId:guid}", async (Guid id, Guid tagId, UpdateTagRequest request, TagService service, Localizer localizer, CancellationToken ct) =>
        {
            var result = await service.UpdateAsync(id, tagId, new UpdateTagCommand(request.Name, request.Color), ct);
            return result.Error is { } error ? ApiProblems.From(error, localizer) : Results.Ok(TagResponse.From(result.Value!));
        });

        tags.MapDelete("/{tagId:guid}", async (Guid id, Guid tagId, TagService service, Localizer localizer, CancellationToken ct) =>
            await service.DeleteAsync(id, tagId, ct) is { } error ? ApiProblems.From(error, localizer) : Results.NoContent());

        return api;
    }
}
