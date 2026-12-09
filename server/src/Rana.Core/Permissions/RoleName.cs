using System.Text;

namespace Rana.Core.Permissions;

public enum RoleNameValidation
{
    Valid,
    Empty,
    TooLong,
}

/// <summary>
/// 역할 이름 규칙. 앞뒤 공백을 지우고 NFC로 맞춘 값을 저장하고(1~64자), 소문자로 맞춘 값이 같으면 같은 이름으로 본다
/// (같은 스코프, 같은 프로젝트 안에서 중복 불가).
/// </summary>
public static class RoleName
{
    public const int MaxLength = 64;
    public const int DescriptionMaxLength = 1024;

    /// <summary>저장하는 이름. 앞뒤 공백을 지우고 NFC로 맞춘다 (macOS의 NFD 한글도 같은 글자로).</summary>
    public static string Clean(string name) => name.Trim().Normalize(NormalizationForm.FormC);

    /// <summary>중복 검사용 (SystemRole.NormalizedName, ProjectRole.NormalizedName).</summary>
    public static string Normalize(string name) => Clean(name).ToLowerInvariant();

    public static RoleNameValidation Validate(string? name) => name is null ? RoleNameValidation.Empty : Clean(name) switch
    {
        { Length: 0 } => RoleNameValidation.Empty,
        { Length: > MaxLength } => RoleNameValidation.TooLong,
        _ => RoleNameValidation.Valid,
    };
}
