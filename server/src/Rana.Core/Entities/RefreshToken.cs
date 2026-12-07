namespace Rana.Core.Entities;

/// <summary>데스크톱과 앱의 갱신 토큰. 원문은 발급할 때만 돌려주고 해시만 남긴다.</summary>
public sealed class RefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }

    /// <summary>발급받은 클라이언트 (예: 노트북 데스크톱).</summary>
    public string? ClientName { get; set; }

    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
