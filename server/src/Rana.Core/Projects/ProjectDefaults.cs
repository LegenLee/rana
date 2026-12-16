using Rana.Core.Entities;
using Rana.Core.Permissions;

namespace Rana.Core.Projects;

/// <summary>새 프로젝트에 함께 넣는 역할 하나. NameKey는 이름을 찾을 locales의 키다 (서버 기본 언어로 넣는다).</summary>
public sealed record DefaultProjectRole(string NameKey, IReadOnlyList<ProjectAction> Actions);

/// <summary>새 프로젝트에 함께 넣는 상태 하나. NameKey는 DefaultProjectRole과 같다.</summary>
public sealed record DefaultTaskStatus(string NameKey, TaskStatusCategory Category, string SortKey);

/// <summary>
/// 새 프로젝트에 넣는 기본 역할과 상태 (기획 문서 2026-12-15 결정). 코드에 고정하고, 1단계에서는 관리자가 이 틀을 고치지 못한다.
/// 넣은 뒤에는 그 프로젝트의 것이라 프로젝트에서 고친다. 여기를 바꿔도 이미 있는 프로젝트는 그대로다.
/// </summary>
public static class ProjectDefaults
{
    public static readonly IReadOnlyList<DefaultProjectRole> Roles =
    [
        new("projects.defaultRoles.member",
        [
            ProjectActions.TaskCreate,
            ProjectActions.TaskUpdate,
            ProjectActions.TaskChangeStatus,
            ProjectActions.TaskDelete,
            ProjectActions.CommentCreate,
            ProjectActions.TagCreate,
        ]),
        new("projects.defaultRoles.viewer", []),
    ];

    /// <summary>칸반 열 순서대로. 정렬 키는 분수 인덱스 문자열이다.</summary>
    public static readonly IReadOnlyList<DefaultTaskStatus> Statuses =
    [
        new("projects.defaultStatuses.todo", TaskStatusCategory.Todo, "a0"),
        new("projects.defaultStatuses.inProgress", TaskStatusCategory.InProgress, "a1"),
        new("projects.defaultStatuses.done", TaskStatusCategory.Done, "a2"),
    ];
}
