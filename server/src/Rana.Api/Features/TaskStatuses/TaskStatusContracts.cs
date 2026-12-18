using Rana.Api.Json;
using Rana.Core.Entities;

namespace Rana.Api.Features.TaskStatuses;

/// <summary>
/// 상태 만들기. 이름은 1~64자(앞뒤 공백 제외, 그 프로젝트 안에서 중복 불가), 색은 #rrggbb이고 생략하면 없음이다.
/// 분류는 todo나 in_progress다 (done은 프로젝트마다 늘 하나라 더 만들 수 없다). 완료 상태 바로 앞에 들어간다.
/// </summary>
public sealed record CreateStatusRequest(string Name, TaskStatusCategory Category, string? Color = null);

/// <summary>상태 고치기. 보낸 필드만 바꾸고, 색에 null을 보내면 지운다. 분류는 todo와 in_progress 사이에서만 바꾼다.</summary>
public sealed record UpdateStatusRequest
{
    public Optional<string?> Name { get; init; }
    public Optional<string?> Color { get; init; }
    public Optional<TaskStatusCategory> Category { get; init; }
}

/// <summary>이 상태의 바로 뒤로 옮긴다. null이면 맨 앞이다. 반드시 보낸다.</summary>
public sealed record MoveStatusRequest(Guid? AfterStatusId);

public sealed record TaskStatusResponse(Guid Id, string Name, TaskStatusCategory Category, string? Color, DateTime CreatedAt, DateTime UpdatedAt)
{
    public static TaskStatusResponse From(TaskItemStatus status) => new(status.Id, status.Name, status.Category, status.Color, status.CreatedAt, status.UpdatedAt);
}

/// <summary>칸반 열 순서대로다.</summary>
public sealed record TaskStatusListResponse(IReadOnlyList<TaskStatusResponse> Statuses);
