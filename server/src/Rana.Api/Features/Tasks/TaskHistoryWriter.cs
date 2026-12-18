using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Rana.Api.Auth;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>이력에 남기는 상태의 그때 값. 상태가 지워지거나 이름이 바뀌어도 읽히고, 작업에 걸린 시간을 분류로 셀 수 있다.</summary>
public sealed record TaskStatusSnapshot(Guid Id, string Name, TaskStatusCategory Category);

/// <summary>이력에 남기는 태그의 그때 값.</summary>
public sealed record TagSnapshot(Guid Id, string Name);

/// <summary>
/// 작업 이력을 쓴다. 바꾸는 일과 같은 SaveChanges에서 저장되도록 더하기만 한다. 누가, 어디서 했는지는 지금 HTTP 요청에서 채운다.
/// 작업 내용이 바뀐 것만 남긴다. 프로젝트 설정(상태와 태그 목록 등)은 감사 기록(AuditWriter)에 남긴다.
/// </summary>
public sealed class TaskHistoryWriter(RanaDbContext db, CurrentUser currentUser)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public void Add(Guid taskId, string field, string? oldValue, string? newValue, DateTime changedAt, string? cause = null) =>
        db.TaskHistory.Add(new TaskHistory
        {
            TaskId = taskId,
            ActorId = currentUser.Id ?? throw new InvalidOperationException("Task history needs a signed-in user."),
            Via = currentUser.Client switch
            {
                ClientKind.Web => ChangeVia.Web,
                ClientKind.Desktop => ChangeVia.Desktop,
                ClientKind.App => ChangeVia.App,
                var client => throw new InvalidOperationException($"Task history does not know the client '{client}'."),
            },
            Field = field,
            OldValue = oldValue,
            NewValue = newValue,
            Cause = cause,
            ChangedAt = changedAt,
        });

    public static string ValueOf(TaskItemStatus status) => JsonSerializer.Serialize(new TaskStatusSnapshot(status.Id, status.Name, status.Category), Json);

    public static string ValueOf(Tag tag) => JsonSerializer.Serialize(new TagSnapshot(tag.Id, tag.Name), Json);

    public static T? Read<T>(string? value)
        where T : class =>
        value is null ? null : JsonSerializer.Deserialize<T>(value, Json);
}
