namespace Rana.Core.Entities;

public enum ClientKind
{
    Web,
    Desktop,
    App,
}

/// <summary>
/// 로그인 한 번이 세션 하나다. 웹 쿠키, 데스크톱·앱의 액세스 토큰과 갱신 토큰이 모두 이 세션의 id(sid)를 담는다.
/// 로그아웃하거나 다른 기기에서 끊으면 RevokedAt이 채워지고, 그 세션의 쿠키와 토큰은 다음 요청부터 막힌다.
/// 쿠키만으로는 서버에 남는 것이 없어, 로그아웃 전에 복사해 둔 쿠키가 만료까지 유효하던 것을 막으려고 둔다.
/// </summary>
public sealed class UserSession
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public ClientKind Client { get; set; }

    /// <summary>데스크톱·앱이 로그인할 때 보낸 이름 (예: 노트북 데스크톱).</summary>
    public string? ClientName { get; set; }

    /// <summary>웹 브라우저의 User-Agent. 기기 목록에서 알아보는 용도.</summary>
    public string? UserAgent { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>마지막으로 쓰인 때. 쓰기를 줄이려고 몇 분에 한 번만 새로 쓴다.</summary>
    public DateTime LastSeenAt { get; set; }

    /// <summary>웹은 쓸 때마다 14일 뒤로, 데스크톱·앱은 갱신할 때마다 30일 뒤로 미룬다.</summary>
    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }
}
