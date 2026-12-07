namespace Rana.Core.Entities;

/// <summary>데스크톱과 앱의 갱신 토큰. 원문은 발급할 때만 돌려주고 해시만 남긴다.</summary>
public sealed class RefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }

    /// <summary>이 토큰이 속한 로그인 세션. 갱신으로 바뀐 토큰도 같은 세션에 남는다. 세션이 끝나면 이 토큰도 쓸 수 없다.</summary>
    public Guid SessionId { get; set; }
    public required string TokenHash { get; set; }

    /// <summary>
    /// 처음 로그인할 때의 User.SecurityStamp. 갱신할 때 사용자의 지금 값과 다르면 거절한다. 갱신으로 바뀐 토큰도 부모의 값을 물려받는다.
    /// 전체 폐기(UPDATE)가 진행 중인 갱신과 겹치면 새로 들어오는 토큰을 놓칠 수 있는데(PostgreSQL READ COMMITTED),
    /// 이 값으로 확인하면 그런 토큰도 다음 갱신에서 막힌다.
    /// </summary>
    public required string SecurityStamp { get; set; }

    /// <summary>발급받은 클라이언트 (예: 노트북 데스크톱).</summary>
    public string? ClientName { get; set; }

    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    /// <summary>
    /// 갱신해서 새 토큰으로 바뀌었을 때 그 새 토큰의 id. 이 값이 있는 토큰이 다시 오면 재사용 규칙(TokenService.RejectReplayAsync)을 따른다.
    /// 로그아웃이나 비밀번호 변경으로 폐기된 토큰은 이 값이 없으므로, 오래된 기기가 깨어나도 다른 기기의 세션을 끊지 않는다.
    /// </summary>
    public Guid? ReplacedById { get; set; }
}
