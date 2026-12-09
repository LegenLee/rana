using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Auth;

/// <summary>요청한 사용자. 한 요청 안에서는 한 번만 DB에서 읽는다.</summary>
public sealed class CurrentUser(IHttpContextAccessor httpContextAccessor, RanaDbContext db)
{
    private User? _user;
    private bool _loaded;

    public Guid? Id =>
        Guid.TryParse(httpContextAccessor.HttpContext?.User.FindFirst(RanaClaims.Subject)?.Value, out var id) ? id : null;

    /// <summary>이 요청의 로그인 세션 id.</summary>
    public Guid? SessionId =>
        Guid.TryParse(httpContextAccessor.HttpContext?.User.FindFirst(RanaClaims.SessionId)?.Value, out var id) ? id : null;

    /// <summary>이 요청의 세션을 만든 클라이언트 (웹, 데스크톱, 앱). 인증할 때 세션을 확인하며 채운다.</summary>
    public ClientKind? Client => httpContextAccessor.HttpContext?.Items[ClientItemKey] as ClientKind?;

    internal const string ClientItemKey = "rana:client";

    /// <summary>쿠키로 인증된 요청인가 (CSRF 검사 대상).</summary>
    public bool IsCookieSession =>
        httpContextAccessor.HttpContext?.User.Identity?.AuthenticationType == AuthSchemes.Cookie;

    public async Task<User?> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!_loaded)
        {
            _loaded = true;
            if (Id is { } id)
            {
                _user = await db.Users.SingleOrDefaultAsync(u => u.Id == id && u.DeletedAt == null, cancellationToken);
            }
        }

        return _user;
    }
}
