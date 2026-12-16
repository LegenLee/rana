using System.Collections.Frozen;

namespace Rana.Core.Permissions;

/// <summary>동작이 어디에 걸리는가. 동작마다 하나다.</summary>
public enum ActionScope
{
    /// <summary>프로그램 전체 (시스템 역할로 준다).</summary>
    System,

    /// <summary>프로젝트 하나 안 (그 프로젝트의 역할로 준다).</summary>
    Project,
}

// 2026-12-09 동작을 스코프별 타입으로 나눔. 시스템 동작 검사에 프로젝트 동작을 넘기는 실수를 컴파일러가 막게 함.
/// <summary>시스템 동작 하나. 인스턴스는 SystemActions에만 있다.</summary>
public sealed class SystemAction
{
    internal SystemAction(string key) => Key = key;

    /// <summary>역할에 저장하는 키 (영역.동사, snake_case).</summary>
    public string Key { get; }

    public override string ToString() => Key;
}

/// <summary>프로젝트 동작 하나. 인스턴스는 ProjectActions에만 있다.</summary>
public sealed class ProjectAction
{
    internal ProjectAction(string key) => Key = key;

    /// <summary>역할에 저장하는 키 (영역.동사, snake_case).</summary>
    public string Key { get; }

    public override string ToString() => Key;
}

/// <summary>프로그램 전체에 걸리는 동작. 시스템 역할로 주고, 엔드포인트에서 RequireAction으로 검사한다.</summary>
public static class SystemActions
{
    public static readonly SystemAction ProjectCreate = new("project.create");

    /// <summary>단체 채팅 만들기. 채팅(2단계)에서 쓴다.</summary>
    public static readonly SystemAction ChatCreateGroup = new("chat.create_group");

    /// <summary>정의한 순서 그대로. 화면에 이 순서로 보인다.</summary>
    public static readonly IReadOnlyList<SystemAction> All = [ProjectCreate, ChatCreateGroup];

    private static readonly FrozenDictionary<string, SystemAction> ByKey = All.ToFrozenDictionary(a => a.Key, StringComparer.Ordinal);

    /// <summary>모르는 키나 프로젝트 동작의 키면 null.</summary>
    public static SystemAction? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var action) ? action : null;
}

/// <summary>프로젝트 하나 안의 동작. 그 프로젝트의 역할로 주고, 서비스에서 PermissionService.JudgeProjectAsync로 판단한다.</summary>
public static class ProjectActions
{
    /// <summary>프로젝트의 이름과 설명 고치기.</summary>
    public static readonly ProjectAction ProjectUpdate = new("project.update");

    /// <summary>작업 상태와 그 분류 관리.</summary>
    public static readonly ProjectAction StatusManage = new("status.manage");

    public static readonly ProjectAction TaskCreate = new("task.create");

    /// <summary>작업의 제목, 내용, 담당자, 날짜 고치기.</summary>
    public static readonly ProjectAction TaskUpdate = new("task.update");

    /// <summary>작업 상태 옮기기 (완료로 옮기기 포함).</summary>
    public static readonly ProjectAction TaskChangeStatus = new("task.change_status");

    /// <summary>작업을 휴지통으로 옮기기.</summary>
    public static readonly ProjectAction TaskDelete = new("task.delete");

    public static readonly ProjectAction CommentCreate = new("comment.create");
    public static readonly ProjectAction TagCreate = new("tag.create");

    // 2026-12-15 프로젝트 구성원 태그의 만들기와 붙이기를 동작으로 더함. 이름 바꾸기와 지우기는 프로젝트 관리자만 한다.
    /// <summary>프로젝트 구성원 태그 만들기.</summary>
    public static readonly ProjectAction MemberTagCreate = new("member_tag.create");

    /// <summary>구성원에게 프로젝트 구성원 태그를 붙이고 떼기.</summary>
    public static readonly ProjectAction MemberTagAssign = new("member_tag.assign");

    /// <summary>정의한 순서 그대로. 화면에 이 순서로 보인다.</summary>
    public static readonly IReadOnlyList<ProjectAction> All =
        [ProjectUpdate, StatusManage, TaskCreate, TaskUpdate, TaskChangeStatus, TaskDelete, CommentCreate, TagCreate, MemberTagCreate, MemberTagAssign];

    private static readonly FrozenDictionary<string, ProjectAction> ByKey = All.ToFrozenDictionary(a => a.Key, StringComparer.Ordinal);

    /// <summary>모르는 키나 시스템 동작의 키면 null.</summary>
    public static ProjectAction? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var action) ? action : null;
}

/// <summary>
/// 두 스코프를 합친 동작 목록. 권한 검사의 단위인 동작은 코드에 고정하고, 역할에는 허용할 동작의 키만 적는다.
/// 키는 뜻도 스코프도 바꾸지 않는다. 바꿔야 하면 새 키를 만든다 (같은 키를 다른 뜻으로 다시 쓰면 옛 역할에 남은 키가 새 권한을 주게 된다).
/// 화면 이름은 locales의 actions.{키}에 있다.
/// </summary>
public static class ActionCatalog
{
    /// <summary>시스템 동작 다음에 프로젝트 동작. 화면에 이 순서로 보인다.</summary>
    public static readonly IReadOnlyList<(string Key, ActionScope Scope)> All =
    [
        .. SystemActions.All.Select(a => (a.Key, ActionScope.System)),
        .. ProjectActions.All.Select(a => (a.Key, ActionScope.Project)),
    ];

    private static readonly FrozenDictionary<string, ActionScope> Scopes = All.ToFrozenDictionary(a => a.Key, a => a.Scope, StringComparer.Ordinal);

    /// <summary>모르는 키면 null.</summary>
    public static ActionScope? ScopeOf(string? key) => key is not null && Scopes.TryGetValue(key, out var scope) ? scope : null;
}
