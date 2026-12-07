namespace Rana.Core.Entities;

public enum UserType
{
    Human,
    Bot,
}

/// <summary>
/// 사용자. 기록(작업 이력, 댓글 등)이 가리키므로 휴지통 기간이 지나도 영구 삭제하지 않는다.
/// </summary>
public sealed class User : ITimestamped, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public UserType Type { get; set; } = UserType.Human;

    /// <summary>입력한 그대로의 아이디 (규칙은 Accounts.Username). 삭제된 계정의 것도 예약된다.</summary>
    public required string Username { get; set; }

    /// <summary>중복 검사와 로그인 조회용. Accounts.Username.Normalize로 만든다 (소문자).</summary>
    public required string NormalizedUsername { get; set; }

    /// <summary>PHC 형식 문자열. 사람은 필수, 봇은 비운다.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>일회용 비밀번호일 때만 채운다.</summary>
    public DateTime? PasswordExpiresAt { get; set; }

    public bool MustChangePassword { get; set; }
    public bool IsAdmin { get; set; }

    /// <summary>봇만. 만든 사람.</summary>
    public Guid? OwnerId { get; set; }

    /// <summary>비밀번호가 바뀌면 갈아서 다른 로그인 세션과 갱신 토큰을 끊는다.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEnd { get; set; }

    public string? Email { get; set; }

    /// <summary>중복 검사용 (NFC, 소문자). 이메일이 있을 때만.</summary>
    public string? NormalizedEmail { get; set; }

    /// <summary>비면 화면에 Username을 보여 준다.</summary>
    public string? Name { get; set; }

    public string? Locale { get; set; }
    public string? TimeZone { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
}
