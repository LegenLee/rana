namespace Rana.Api.Auth;

public static class AuthSchemes
{
    /// <summary>요청을 보고 Bearer 또는 Cookie로 넘기는 기본 방식.</summary>
    public const string Default = "rana";

    /// <summary>웹. HttpOnly 쿠키.</summary>
    public const string Cookie = "rana-cookie";

    /// <summary>데스크톱과 앱. 15분짜리 JWT 액세스 토큰.</summary>
    public const string Bearer = "rana-bearer";
}

public static class RanaClaims
{
    public const string Subject = "sub";

    /// <summary>발급 당시의 User.SecurityStamp. 다르면 그 세션은 끊는다.</summary>
    public const string SecurityStamp = "ss";

    /// <summary>로그인 세션 id (UserSession.Id). 세션이 끝나면 그 세션의 쿠키와 토큰은 막힌다.</summary>
    public const string SessionId = "sid";
}

public static class Policies
{
    public const string Admin = "admin";
}
