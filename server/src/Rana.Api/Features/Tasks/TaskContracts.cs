using System.Text.Json;
using Rana.Api.Features.Users;
using Rana.Api.Json;
using Rana.Core.Entities;
using Rana.Core.Projects;

namespace Rana.Api.Features.Tasks;

/// <summary>
/// 작업 만들기. 제목은 1~512자(앞뒤 공백 제외), 본문은 65,536자까지의 Markdown이다. 날짜는 yyyy-MM-dd다.
/// StatusId를 생략하면 시작 전 분류의 첫 상태다. 어느 상태든 맨 아래에 들어간다. 담당자는 그 프로젝트의 구성원만 된다.
/// </summary>
public sealed record CreateTaskRequest(
    string Title,
    string? Content = null,
    Guid? StatusId = null,
    Guid? AssigneeId = null,
    DateOnly? StartDate = null,
    DateOnly? DueDate = null,
    Guid[]? TagIds = null);

/// <summary>
/// 작업 고치기. 보낸 필드만 바꾸고, null을 보내면 지운다 (제목에 null은 400). Version은 고치기 전에 읽은 값이고 반드시 보낸다.
/// init 속성으로 두는 까닭은 UpdateUserRequest와 같다.
/// </summary>
public sealed record UpdateTaskRequest
{
    public required int Version { get; init; }
    public Optional<string?> Title { get; init; }
    public Optional<string?> Content { get; init; }
    public Optional<Guid?> AssigneeId { get; init; }
    public Optional<DateOnly?> StartDate { get; init; }
    public Optional<DateOnly?> DueDate { get; init; }

    /// <summary>받지 않는다. 보내면 400 task_field_not_editable이다 (PUT /tasks/{id}/position으로 옮긴다).</summary>
    public Optional<JsonElement> StatusId { get; init; }

    /// <summary>받지 않는다. 보내면 400 task_field_not_editable이다 (POST, DELETE /tasks/{id}/tags/{tagId}로 하나씩 붙이고 뗀다).</summary>
    public Optional<JsonElement> TagIds { get; init; }
}

/// <summary>
/// 상태와 열 안의 순서 옮기기. AfterTaskId는 그 열에서 바로 위에 올 작업이다: null이면 맨 위, 생략하면 맨 아래다.
/// 생략하고 이미 그 상태에 있으면 자리도 그대로 둔다.
/// </summary>
public sealed record MoveTaskRequest
{
    public required Guid StatusId { get; init; }
    public Optional<Guid?> AfterTaskId { get; init; }
}

public sealed record TaskStatusSummary(Guid Id, string Name, TaskStatusCategory Category, string? Color)
{
    public static TaskStatusSummary From(TaskItemStatus status) => new(status.Id, status.Name, status.Category, status.Color);
}

public sealed record TagSummary(Guid Id, string Name, string? Color)
{
    public static TagSummary From(Tag tag) => new(tag.Id, tag.Name, tag.Color);
}

/// <summary>목록의 작업 하나. Number는 RANA-123 꼴의 작업 번호다. 본문은 싣지 않는다. DeletedAt이 있으면 휴지통에 있다.</summary>
public sealed record TaskResponse(
    Guid Id,
    Guid ProjectId,
    string Number,
    string Title,
    TaskStatusSummary Status,
    UserSummary? Assignee,
    UserSummary Author,
    DateOnly? StartDate,
    DateOnly? DueDate,
    IReadOnlyList<TagSummary> Tags,
    DateTime? CompletedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? DeletedAt,
    int Version)
{
    public static TaskResponse From(TaskRow row) => new(
        row.Id,
        row.ProjectId,
        TaskNumber.Format(row.ProjectKey, row.Number),
        row.Title,
        TaskStatusSummary.From(row.Status),
        row.Assignee is null ? null : UserSummary.From(row.Assignee),
        UserSummary.From(row.Author),
        row.StartDate,
        row.DueDate,
        [.. row.Tags.Select(TagSummary.From)],
        row.CompletedAt,
        row.CreatedAt,
        row.UpdatedAt,
        row.DeletedAt,
        row.Version);
}

public sealed record TaskDetailResponse(
    Guid Id,
    Guid ProjectId,
    string Number,
    string Title,
    string? Content,
    TaskStatusSummary Status,
    UserSummary? Assignee,
    UserSummary Author,
    DateOnly? StartDate,
    DateOnly? DueDate,
    IReadOnlyList<TagSummary> Tags,
    DateTime? CompletedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? DeletedAt,
    int Version)
{
    public static TaskDetailResponse From(TaskView view)
    {
        var task = TaskResponse.From(view.Task);
        return new(
            task.Id,
            task.ProjectId,
            task.Number,
            task.Title,
            view.Content,
            task.Status,
            task.Assignee,
            task.Author,
            task.StartDate,
            task.DueDate,
            task.Tags,
            task.CompletedAt,
            task.CreatedAt,
            task.UpdatedAt,
            task.DeletedAt,
            task.Version);
    }
}

public sealed record TaskListResponse(IReadOnlyList<TaskResponse> Tasks, int Total);

/// <summary>
/// 이력의 값 하나. 항목에 따라 하나만 채운다: 상태는 Status, 태그는 Tag, 담당자는 User, 그 밖(제목, 본문, 날짜)은 Text다.
/// 상태와 태그는 그때의 이름이고, 사용자는 지금 이름이다.
/// </summary>
public sealed record TaskHistoryValue(string? Text = null, TaskStatusSnapshot? Status = null, TagSnapshot? Tag = null, UserSummary? User = null);

/// <summary>
/// 작업 이력 한 줄. 값이 없었거나 없어졌으면 Old나 New가 null이다.
/// 목록에서는 본문 항목(field content)의 Old와 New를 비운다. 하나를 읽으면 고치기 전과 후의 본문이 있다.
/// Cause는 다른 일에 딸려 바뀌었을 때만 있다 (status_deleted, member_removed, member_left).
/// </summary>
public sealed record TaskHistoryResponse(
    Guid Id,
    string Field,
    TaskHistoryValue? Old,
    TaskHistoryValue? New,
    string? Cause,
    UserSummary Actor,
    ChangeVia Via,
    DateTime ChangedAt)
{
    public static TaskHistoryResponse From(TaskHistoryRow row) => new(
        row.Id,
        row.Field,
        Value(row.Field, row.Old, row.OldUser),
        Value(row.Field, row.New, row.NewUser),
        row.Cause,
        UserSummary.From(row.Actor),
        row.Via,
        row.ChangedAt);

    private static TaskHistoryValue? Value(string field, string? value, User? user) => value is null ? null : field switch
    {
        TaskHistoryFields.Status => new TaskHistoryValue(Status: TaskHistoryWriter.Read<TaskStatusSnapshot>(value)),
        TaskHistoryFields.TagAdded or TaskHistoryFields.TagRemoved => new TaskHistoryValue(Tag: TaskHistoryWriter.Read<TagSnapshot>(value)),
        TaskHistoryFields.Assignee => user is null ? null : new TaskHistoryValue(User: UserSummary.From(user)),
        _ => new TaskHistoryValue(Text: value),
    };
}

/// <summary>최신순이다.</summary>
public sealed record TaskHistoryListResponse(IReadOnlyList<TaskHistoryResponse> History);
