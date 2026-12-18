namespace Rana.Core.Projects;

/// <summary>
/// 프로젝트 구성원 태그의 이름. ProjectText로 다듬은 1~64자이고, 소문자로 맞춘 값이 같으면 같은 이름이다 (프로젝트 안에서 중복 불가).
/// 색은 HexColor를 따른다.
/// </summary>
public static class MemberTagRules
{
    public const int NameMaxLength = 64;
}
