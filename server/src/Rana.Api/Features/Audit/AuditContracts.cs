using System.Text.Json;
using Rana.Core.Entities;

namespace Rana.Api.Features.Audit;

/// <summary>
/// 감사 기록 한 줄. Details는 저장한 JSON 그대로다 (허용한 필드만 담겨 있다). 화면은 글자로만 그려야 한다 (HTML로 해석하지 않는다).
/// 집계 행은 Count가 1보다 클 수 있고, OccurredAt은 구간의 시작, LastOccurredAt은 마지막 시도다.
/// IpAddress는 리버스 프록시 설정을 정하기 전에는 직접 연결한 주소다.
/// </summary>
public sealed record AuditLogResponse(
    Guid Id,
    DateTime OccurredAt,
    string Event,
    AuditActorKind ActorKind,
    Guid? ActorId,
    string? ActorUsername,
    string? ActorName,
    AuditVia? Via,
    Guid? SessionId,
    string? TargetType,
    Guid? TargetId,
    Guid? ProjectId,
    JsonElement? Details,
    string? IpAddress,
    string? UserAgent,
    int Count,
    DateTime? LastOccurredAt)
{
    public static AuditLogResponse From(AuditRow row) => new(
        row.Log.Id,
        row.Log.OccurredAt,
        row.Log.Event,
        row.Log.ActorKind,
        row.Log.ActorId,
        row.ActorUsername,
        row.ActorName,
        row.Log.Via,
        row.Log.SessionId,
        row.Log.TargetType,
        row.Log.TargetId,
        row.Log.ProjectId,
        row.Log.Details is { } details ? JsonDocument.Parse(details).RootElement.Clone() : null,
        row.Log.IpAddress,
        row.Log.UserAgent,
        row.Log.Count,
        row.Log.LastOccurredAt);
}

public sealed record AuditLogListResponse(IReadOnlyList<AuditLogResponse> Logs);
