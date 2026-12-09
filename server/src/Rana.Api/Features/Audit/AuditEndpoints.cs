using Rana.Api.Auth;
using Rana.Api.Localization;

namespace Rana.Api.Features.Audit;

/// <summary>감사 기록 읽기 (관리자 전용). 고치거나 지우는 API는 없다. HTTP 요청을 받아 AuditService를 부르기만 한다.</summary>
public static class AuditEndpoints
{
    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder api)
    {
        var logs = api.MapGroup("/admin/audit-logs")
            .WithTags("Admin")
            .RequireAuthorization(Policies.Admin)
            .RequireCsrf()
            .RequirePasswordChanged();

        logs.MapGet("", async (
            Guid? before,
            int? limit,
            string? @event,
            Guid? actorId,
            string? targetType,
            Guid? targetId,
            Guid? projectId,
            DateTime? from,
            DateTime? to,
            AuditService service,
            Localizer localizer,
            CancellationToken ct) =>
        {
            var query = new AuditQuery(before, limit ?? AuditQuery.DefaultLimit, @event, actorId, targetType, targetId, projectId, ToUtc(from), ToUtc(to));
            if (query is not { Limit: >= 1 and <= AuditQuery.MaxLimit })
            {
                return ApiProblems.From(ServiceError.BadRequest("invalid_request"), localizer);
            }

            // 없는 기록을 커서로 주면 어디서부터인지 알 수 없다.
            return await service.ListAsync(query, ct) is { } rows
                ? Results.Ok(new AuditLogListResponse([.. rows.Select(AuditLogResponse.From)]))
                : ApiProblems.From(ServiceError.BadRequest("invalid_request"), localizer);
        });

        return api;
    }

    /// <summary>시간대가 붙은 값은 UTC로 바꾸고, 붙지 않은 값은 UTC로 본다 (저장한 시각이 모두 UTC다).</summary>
    private static DateTime? ToUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        { Kind: DateTimeKind.Unspecified } unspecified => DateTime.SpecifyKind(unspecified, DateTimeKind.Utc),
        var utc => utc,
    };
}
