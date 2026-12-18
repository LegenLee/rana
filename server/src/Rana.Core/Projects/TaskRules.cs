using Rana.Core.Entities;

namespace Rana.Core.Projects;

/// <summary>작업, 작업 상태, 작업 태그의 길이와 기본 상태 (기획 문서 2026-12-16 결정).</summary>
public static class TaskRules
{
    public const int TitleMaxLength = 512;

    /// <summary>본문의 최대 길이. 고칠 때마다 고치기 전의 본문을 통째로 이력에 남기므로 끝을 둔다.</summary>
    public const int ContentMaxLength = 65536;

    /// <summary>상태와 작업 태그의 이름. ProjectText로 다듬고, 소문자로 맞춘 값이 같으면 같은 이름이다 (프로젝트 안에서 중복 불가).</summary>
    public const int NameMaxLength = 64;

    /// <summary>
    /// 상태를 정하지 않은 작업이 들어가는 상태: 시작 전 분류의 첫 상태, 없으면 완료가 아닌 첫 상태. statuses는 열 순서대로 준다.
    /// 완료가 아닌 상태는 프로젝트에 늘 하나 이상 있다 (마지막 것은 지울 수 없다).
    /// </summary>
    public static TaskItemStatus DefaultStatus(IReadOnlyCollection<TaskItemStatus> statuses) =>
        statuses.FirstOrDefault(s => s.Category == TaskStatusCategory.Todo) ?? statuses.First(s => s.Category != TaskStatusCategory.Done);
}
