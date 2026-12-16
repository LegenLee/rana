using System.Text;

namespace Rana.Core.Projects;

public enum TextValidation
{
    Valid,
    Empty,
    TooLong,
}

/// <summary>
/// 사람이 적는 이름과 설명의 공통 다듬기. 앞뒤 공백을 지우고 NFC로 맞춘다 (macOS의 NFD 한글도 같은 글자로).
/// 이름은 비면 안 되고, 설명은 비면 없음(null)이다.
/// </summary>
public static class ProjectText
{
    /// <summary>프로젝트 이름의 최대 길이.</summary>
    public const int NameMaxLength = 256;

    /// <summary>
    /// 프로젝트 설명의 최대 길이. 고칠 때 감사 기록에 전과 후를 함께 남기므로 역할 설명과 같게 둔다
    /// (Features.Audit.AuditWriter.DetailsMaxLength 안에 이름의 전과 후까지 들어가게).
    /// </summary>
    public const int DescriptionMaxLength = 1024;

    public static string Clean(string text) => text.Trim().Normalize(NormalizationForm.FormC);

    /// <summary>중복 검사용. 다듬은 값을 소문자로 맞춘다.</summary>
    public static string Normalize(string text) => Clean(text).ToLowerInvariant();

    public static TextValidation Validate(string? text, int maxLength) => text is null ? TextValidation.Empty : Clean(text) switch
    {
        { Length: 0 } => TextValidation.Empty,
        var cleaned when cleaned.Length > maxLength => TextValidation.TooLong,
        _ => TextValidation.Valid,
    };
}
