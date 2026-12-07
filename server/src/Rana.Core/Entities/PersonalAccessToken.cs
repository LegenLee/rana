namespace Rana.Core.Entities;

/// <summary>
/// LLM 연동용 개인 토큰. 실제 권한은 사용자 권한과 Actions의 교집합이다.
/// 관리자의 토큰도 Actions에 적은 동작만 허용한다.
/// </summary>
public sealed class PersonalAccessToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }

    /// <summary>사용자가 붙이는 이름 (예: 노트북 Claude Code).</summary>
    public required string Name { get; set; }

    /// <summary>토큰 앞 몇 글자. 목록에서 알아보는 용도.</summary>
    public required string TokenPrefix { get; set; }

    public required string TokenHash { get; set; }
    public string[] Actions { get; set; } = [];

    /// <summary>비면 사용자가 접근할 수 있는 모든 프로젝트.</summary>
    public Guid[]? ProjectIds { get; set; }

    public DateTime? ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }

    /// <summary>폐기한 토큰도 기록 보존용으로 남긴다.</summary>
    public DateTime? RevokedAt { get; set; }

    public DateTime CreatedAt { get; set; }
}
