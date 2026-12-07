using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.IdentityModel.JsonWebTokens;
using Rana.Api.Auth;
using Rana.Api.Features.Auth;
using Rana.Api.Features.Sessions;

namespace Rana.Api.Tests;

/// <summary>API 테스트가 함께 쓰는 HTTP 도우미.</summary>
internal static class TestHttp
{
    /// <summary>서버와 같은 JSON 설정 (열거형은 snake_case 문자열).</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static Task<HttpResponseMessage> LoginAsync(HttpClient client, string username, string password, string kind = "web", string? clientName = null) =>
        client.PostAsJsonAsync("/api/v1/auth/login", new { username, password, client = kind, clientName });

    /// <summary>데스크톱이나 앱으로 로그인해 토큰을 받는다.</summary>
    public static async Task<TokenPair> LoginTokensAsync(HttpClient client, string username, string password, string kind = "desktop")
    {
        var response = await LoginAsync(client, username, password, kind);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;
    }

    /// <summary>로그인한 뒤에 CSRF 토큰을 받아 이후 요청의 헤더에 싣는다.</summary>
    public static async Task UseCsrfAsync(HttpClient client)
    {
        var csrf = await client.GetFromJsonAsync<CsrfResponse>("/api/v1/auth/csrf");
        client.DefaultRequestHeaders.Remove(CsrfFilter.HeaderName);
        client.DefaultRequestHeaders.Add(CsrfFilter.HeaderName, csrf!.Token);
    }

    public static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    /// <summary>로그인된 기기 목록.</summary>
    public static async Task<SessionResponse[]> SessionsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SessionResponse[]>("/api/v1/me/sessions", Json))!;

    /// <summary>액세스 토큰(JWT)에 든 세션 id.</summary>
    public static Guid SessionIdOf(string accessToken) =>
        Guid.Parse(new JsonWebTokenHandler().ReadJsonWebToken(accessToken).GetClaim(RanaClaims.SessionId).Value);

    /// <summary>로그인 응답의 Set-Cookie에서 이름=값 부분만 꺼낸다.</summary>
    public static string CookieFrom(HttpResponseMessage response, string name) =>
        response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith(name + "=", StringComparison.Ordinal)).Split(';')[0];

    public static HttpRequestMessage Bearer(HttpMethod method, string url, string accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }
}
