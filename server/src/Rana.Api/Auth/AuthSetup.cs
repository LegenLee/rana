using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;
using Rana.Api.Features.Sessions;
using Rana.Api.Localization;

namespace Rana.Api.Auth;

public sealed record DataDirectoryStatus(string Path, IReadOnlyList<string> SharedDirectories);

public sealed class JwtSettings(SymmetricSecurityKey signingKey)
{
    public const string Issuer = "rana";
    public const string Audience = "rana-clients";
    public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(15);

    public SymmetricSecurityKey SigningKey { get; } = signingKey;
}

public static class AuthSetup
{
    public static IServiceCollection AddRanaAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var sharedDirectories = new List<string>();
        var dataDirectory = ResolveDataDirectory(configuration, environment, sharedDirectories);

        // 쿠키 암호화 키. 데이터 폴더에 두어 서버를 다시 켜도 로그인이 유지되게 한다.
        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(EnsurePrivateDirectory(Path.Combine(dataDirectory, "keys"), sharedDirectories)))
            .SetApplicationName("rana");

        var signingKey = LoadOrCreateSigningKey(Path.Combine(dataDirectory, "jwt-signing.key"));
        services.AddSingleton(new JwtSettings(signingKey));
        services.AddSingleton(new DataDirectoryStatus(dataDirectory, sharedDirectories));

        services.AddAuthentication(AuthSchemes.Default)
            .AddPolicyScheme(AuthSchemes.Default, displayName: null, options =>
            {
                options.ForwardDefaultSelector = context =>
                    context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                        ? AuthSchemes.Bearer
                        : AuthSchemes.Cookie;
            })
            .AddCookie(AuthSchemes.Cookie, options =>
            {
                options.Cookie.Name = "rana_session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                // HTTPS로 들어온 요청에는 Secure를 붙인다. 공인 인증서 없이 HTTP로 쓰는 설치도 있어 Always로 두지 않는다.
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                // 쿠키는 세션 id만 나르고, 만료는 서버의 sessions 행이 정한다 (14일 슬라이딩, 로그인부터 90일 상한).
                // 쿠키 자체의 슬라이딩은 수명의 절반이 지나야 다시 발급되어, 쓰고 있는데도 7~14일 만에 끝날 수 있으므로 쓰지 않는다.
                options.ExpireTimeSpan = SessionService.WebMaxLifetime;
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = async context =>
                {
                    if (!await IsSessionCurrentAsync(context.HttpContext, context.Principal))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(AuthSchemes.Cookie);
                    }
                };
                // API 서버라 로그인 페이지로 보내지 않고, 다른 오류와 같은 모양(code가 든 Problem Details)으로 답한다.
                options.Events.OnRedirectToLogin = context =>
                    WriteProblemAsync(context.HttpContext, StatusCodes.Status401Unauthorized, "unauthorized");
                options.Events.OnRedirectToAccessDenied = context =>
                    WriteProblemAsync(context.HttpContext, StatusCodes.Status403Forbidden, "forbidden");
            })
            .AddJwtBearer(AuthSchemes.Bearer, options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = JwtSettings.Issuer,
                    ValidAudience = JwtSettings.Audience,
                    IssuerSigningKey = signingKey,
                    ValidateIssuerSigningKey = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = RanaClaims.Subject,
                    // CurrentUser.IsCookieSession이 쿠키(AuthSchemes.Cookie)와 구별할 수 있게 이름을 붙인다.
                    AuthenticationType = AuthSchemes.Bearer,
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        if (!await IsSessionCurrentAsync(context.HttpContext, context.Principal))
                        {
                            context.Fail("session revoked");
                        }
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.Headers.WWWAuthenticate = "Bearer";
                        await WriteProblemAsync(context.HttpContext, StatusCodes.Status401Unauthorized, "unauthorized");
                    },
                    OnForbidden = context =>
                        WriteProblemAsync(context.HttpContext, StatusCodes.Status403Forbidden, "forbidden"),
                };
            });

        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(new AuthorizationPolicyBuilder(AuthSchemes.Default).RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.Admin, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.Default)
                .RequireAuthenticatedUser()
                .AddRequirements(new AdminRequirement()));
        services.AddScoped<IAuthorizationHandler, AdminRequirementHandler>();

        services.AddAntiforgery(options =>
        {
            options.HeaderName = CsrfFilter.HeaderName;
            options.Cookie.Name = "rana_csrf";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });

        services.AddScoped<CurrentUser>();
        return services;
    }

    /// <summary>
    /// 사용자가 삭제되지 않았고, 발급 당시의 securityStamp가 지금 값과 같고, 로그인 세션이 살아 있는지 본다 (쿼리 하나).
    /// </summary>
    private static async Task<bool> IsSessionCurrentAsync(HttpContext httpContext, ClaimsPrincipal? principal)
    {
        var subject = principal?.FindFirst(RanaClaims.Subject)?.Value;
        var stamp = principal?.FindFirst(RanaClaims.SecurityStamp)?.Value;
        var session = principal?.FindFirst(RanaClaims.SessionId)?.Value;
        if (!Guid.TryParse(subject, out var userId) || stamp is null || !Guid.TryParse(session, out var sessionId))
        {
            return false;
        }

        var sessions = httpContext.RequestServices.GetRequiredService<SessionService>();
        if (await sessions.ValidateAsync(userId, stamp, sessionId, httpContext.RequestAborted) is not { } client)
        {
            return false;
        }

        httpContext.Items[CurrentUser.ClientItemKey] = client;
        return true;
    }

    private static Task WriteProblemAsync(HttpContext httpContext, int status, string code)
    {
        var localizer = httpContext.RequestServices.GetRequiredService<Localizer>();
        return ApiProblems.From(new ServiceError(status, code), localizer).ExecuteAsync(httpContext);
    }

    private const int SigningKeyBytes = 64;
    private const int MinSigningKeyBytes = 32;

    /// <summary>서버 시작 로그에 남길 경고: 그룹이나 다른 사용자에게 열려 있는 데이터 폴더.</summary>
    public static WebApplication WarnIfDataDirectoryIsShared(this WebApplication app)
    {
        foreach (var path in app.Services.GetRequiredService<DataDirectoryStatus>().SharedDirectories)
        {
            app.Logger.LogWarning(
                "The data directory is accessible to its group or other users: {Path}. It holds the token signing key and cookie encryption keys; restrict it to the owner (700).",
                path);
        }

        return app;
    }

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode SharedBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private static string ResolveDataDirectory(IConfiguration configuration, IHostEnvironment environment, ICollection<string> sharedDirectories)
    {
        var configured = configuration["Rana:DataDirectory"] ?? "data";
        var path = Path.IsPathRooted(configured) ? configured : Path.Combine(environment.ContentRootPath, configured);
        return EnsurePrivateDirectory(path, sharedDirectories);
    }

    /// <summary>
    /// 새로 만드는 폴더는 소유자만 들어갈 수 있게(700) 만든다. 리눅스에서 DataProtection 키 XML은 암호화되지 않은 채 저장되므로,
    /// 폴더 권한이 다른 로컬 사용자를 막는 벽이다.
    /// 이미 있는 폴더의 권한은 바꾸지 않는다. chmod는 소유자만 할 수 있어 다른 uid 소유의 볼륨(OpenShift, bind mount)에서는
    /// 서버가 뜨지 못하고, 운영자가 일부러 준 그룹 권한(백업 도구 등)을 말없이 지우게 되기 때문이다. 열려 있으면 경고만 남긴다.
    /// </summary>
    private static string EnsurePrivateDirectory(string path, ICollection<string> sharedDirectories)
    {
        if (Directory.Exists(path))
        {
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & SharedBits) != 0)
            {
                sharedDirectories.Add(path);
            }

            return path;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, OwnerOnly);
        }

        return path;
    }

    /// <summary>
    /// 처음부터 600 권한의 임시 파일에 쓴 뒤 제자리로 옮긴다. 다른 사용자가 읽을 수 있는 순간이 없고, 쓰다 만 파일이 남지 않는다.
    /// 서버 둘이 동시에 처음 뜨면 먼저 옮긴 쪽의 키를 쓴다.
    /// </summary>
    private static SymmetricSecurityKey LoadOrCreateSigningKey(string path)
    {
        if (!File.Exists(path))
        {
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var writer = new StreamWriter(temporary, options))
            {
                writer.Write(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(SigningKeyBytes)));
            }

            try
            {
                File.Move(temporary, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path))
            {
                File.Delete(temporary);
            }
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(File.ReadAllText(path).Trim());
        }
        catch (FormatException)
        {
            key = [];
        }

        if (key.Length < MinSigningKeyBytes)
        {
            throw new InvalidOperationException(
                $"The JWT signing key file is corrupted: {path}. Delete it and restart to create a new key (access tokens issued before that become invalid).");
        }

        return new SymmetricSecurityKey(key);
    }
}
