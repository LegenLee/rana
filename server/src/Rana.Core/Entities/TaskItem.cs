namespace Rana.Core.Entities;

// .NET의 System.Threading.Tasks.Task, TaskStatus와 겹치지 않도록 클래스 이름은 TaskItem으로 한다.
// 테이블 이름은 tasks, task_statuses다.

public enum TaskStatusCategory
{
    Todo,
    InProgress,
    Done,
}

/// <summary>작업 상태. 이름은 프로젝트마다 자유롭고, 집계와 LLM은 분류를 본다. done은 프로젝트마다 늘 하나다.</summary>
public sealed class TaskItemStatus : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ProjectId { get; set; }
    public required string Name { get; set; }

    /// <summary>중복 검사용 (앞뒤 공백 제거, NFC, 소문자). 프로젝트 안에서 중복될 수 없다.</summary>
    public required string NormalizedName { get; set; }

    public TaskStatusCategory Category { get; set; }

    /// <summary>칸반 열 순서 (분수 인덱스 문자열. SortKeys).</summary>
    public required string SortKey { get; set; }

    public string? Color { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class TaskItem : ITimestamped, ISoftDeletable, IVersioned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ProjectId { get; set; }

    /// <summary>프로젝트별 순번. 작업 번호는 Project.Key와 합쳐 RANA-123처럼 보인다.</summary>
    public int Number { get; set; }

    public Guid StatusId { get; set; }

    /// <summary>칸반 열 안의 순서 (분수 인덱스 문자열. 정수 아님). 휴지통에 있는 작업도 자리를 지켜, 복원하면 제자리로 돌아온다.</summary>
    public required string SortKey { get; set; }

    public required string Title { get; set; }

    /// <summary>Markdown. frontmatter는 떼어 내고 저장한다.</summary>
    public string? Content { get; set; }

    /// <summary>비면 미할당. 그 프로젝트의 구성원만 가리킬 수 있다 (복합 FK). 구성원에서 빠지면 비운다.</summary>
    public Guid? AssigneeId { get; set; }

    public Guid AuthorId { get; set; }

    public DateOnly? StartDate { get; set; }
    public DateOnly? DueDate { get; set; }

    /// <summary>완료 분류로 옮길 때 자동으로 기록한다.</summary>
    public DateTime? CompletedAt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }

    /// <summary>제목, 본문, 담당자, 날짜를 고칠 때마다 오른다. 상태와 순서, 태그, 휴지통은 올리지 않는다.</summary>
    public int Version { get; set; }
}

/// <summary>작업 태그. 프로젝트 구성원 태그(ProjectMemberTag)와 다른 목록이다.</summary>
public sealed class Tag
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ProjectId { get; set; }
    public required string Name { get; set; }

    /// <summary>중복 검사용 (앞뒤 공백 제거, NFC, 소문자).</summary>
    public required string NormalizedName { get; set; }

    public string? Color { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>작업에 붙인 태그. 같은 프로젝트의 작업과 태그만 이을 수 있다 (복합 FK).</summary>
public sealed class TaskTag
{
    public Guid ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public Guid TagId { get; set; }
}

public sealed class TaskComment : ITimestamped, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TaskId { get; set; }

    /// <summary>답글용. 한 단계까지만.</summary>
    public Guid? ParentId { get; set; }

    public Guid AuthorId { get; set; }
    public required string Content { get; set; }

    /// <summary>렌더링된 글자 기준 위치.</summary>
    public int? HighlightStart { get; set; }

    public int? HighlightEnd { get; set; }

    /// <summary>선택한 글자와 앞뒤 문맥. 내용이 바뀌면 이것으로 위치를 다시 잡는다.</summary>
    public string? HighlightQuote { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
}

public enum ChangeVia
{
    Web,
    Desktop,
    App,
    Llm,
}

/// <summary>작업 이력. 작업 내용이 바뀐 항목마다 한 줄이다. 작업을 영구 삭제하면 함께 지워진다.</summary>
public sealed class TaskHistory
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TaskId { get; set; }

    /// <summary>바꾼 사람.</summary>
    public Guid ActorId { get; set; }

    public ChangeVia Via { get; set; }

    /// <summary>바뀐 항목 (TaskHistoryFields).</summary>
    public required string Field { get; set; }

    /// <summary>바뀌기 전의 값. 본문이면 고치기 전의 본문 전체다. 상태와 태그는 그때의 값을 담은 JSON, 담당자는 사용자 id다.</summary>
    public string? OldValue { get; set; }

    /// <summary>바뀐 뒤의 값. 본문이면 비운다 (다음 본문 이력이나 지금 본문에서 가져온다).</summary>
    public string? NewValue { get; set; }

    /// <summary>다른 일에 딸려 바뀌었으면 그 까닭 (TaskHistoryCauses). 사람이 직접 바꿨으면 null이다.</summary>
    public string? Cause { get; set; }

    public DateTime ChangedAt { get; set; }
}
