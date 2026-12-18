namespace Rana.Core.Projects;

/// <summary>작업 이력의 바뀐 항목. 코드에 고정하고 뜻을 바꾸지 않는다. 화면 이름은 웹의 로케일에 둔다.</summary>
public static class TaskHistoryFields
{
    /// <summary>만들었다. 값은 없다: 처음 값은 그 항목의 첫 이력이나 지금 값에서 알 수 있다.</summary>
    public const string Created = "created";

    public const string Title = "title";

    /// <summary>고치기 전의 본문 전체를 OldValue에 담고, NewValue는 비운다.</summary>
    public const string Content = "content";

    /// <summary>상태의 id, 이름, 분류를 그때의 값으로 담는다 (JSON).</summary>
    public const string Status = "status";

    /// <summary>사용자 id.</summary>
    public const string Assignee = "assignee";

    /// <summary>yyyy-MM-dd.</summary>
    public const string StartDate = "start_date";

    /// <summary>yyyy-MM-dd.</summary>
    public const string DueDate = "due_date";

    /// <summary>붙인 태그의 id와 이름을 NewValue에 담는다 (JSON).</summary>
    public const string TagAdded = "tag_added";

    /// <summary>뗀 태그의 id와 이름을 OldValue에 담는다 (JSON).</summary>
    public const string TagRemoved = "tag_removed";

    /// <summary>휴지통으로 옮겼다.</summary>
    public const string Trashed = "trashed";

    public const string Restored = "restored";
}

/// <summary>사람이 그 작업을 직접 바꾼 것이 아니라, 다른 일에 딸려 바뀐 까닭.</summary>
public static class TaskHistoryCauses
{
    /// <summary>작업이 있던 상태를 지웠다.</summary>
    public const string StatusDeleted = "status_deleted";

    /// <summary>담당자가 구성원에서 빠졌다 (프로젝트 관리자가 뺌).</summary>
    public const string MemberRemoved = "member_removed";

    /// <summary>담당자가 스스로 프로젝트를 나갔다.</summary>
    public const string MemberLeft = "member_left";
}
