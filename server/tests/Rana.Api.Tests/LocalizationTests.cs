using System.Net.Http.Json;
using System.Text.Json;
using Rana.Api.Localization;

namespace Rana.Api.Tests;

public sealed class MessageCatalogTests
{
    private readonly MessageCatalog _catalog = new("ko");

    [Fact]
    public void Korean_and_english_have_the_same_keys()
    {
        var ko = _catalog.KeysOf("ko").ToHashSet();
        var en = _catalog.KeysOf("en").ToHashSet();

        Assert.Empty(ko.Except(en)); // 영어 번역이 빠진 키
        Assert.Empty(en.Except(ko)); // 한국어에 없는 키
    }

    [Theory]
    [InlineData("ko", "ko")]
    [InlineData("ko-KR", "ko")]
    [InlineData("en-US", "en")]
    [InlineData("EN", "en")]
    [InlineData("fr", null)]
    [InlineData(null, null)]
    public void Resolves_region_tags_to_available_languages(string? requested, string? expected)
    {
        Assert.Equal(expected, _catalog.Resolve(requested));
    }

    [Fact]
    public void Fills_placeholders_and_falls_back()
    {
        var parameters = new Dictionary<string, object> { ["min"] = 8 };

        Assert.Equal("비밀번호는 8자 이상이어야 합니다.", _catalog.Get("ko", "errors.password_too_short", parameters));
        Assert.Equal("The password must be at least 8 characters.", _catalog.Get("en", "errors.password_too_short", parameters));
        // 없는 언어는 서버 기본 언어로, 없는 키는 키 그대로
        Assert.Equal("비밀번호는 8자 이상이어야 합니다.", _catalog.Get("fr", "errors.password_too_short", parameters));
        Assert.Equal("errors.no_such_code", _catalog.Get("ko", "errors.no_such_code"));
    }
}

public sealed class LocalizedApiTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<HttpResponseMessage> LoginAsync(string acceptLanguage, string username, string password)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(acceptLanguage);
        return await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password, client = "web" });
    }

    [Fact]
    public async Task Detail_follows_accept_language_while_code_stays()
    {
        var english = await LoginAsync("en-US,en;q=0.9", "nobody", "whatever password");
        var korean = await LoginAsync("ko-KR", "nobody", "whatever password");

        var en = await ProblemAsync(english);
        var ko = await ProblemAsync(korean);
        Assert.Equal("invalid_credentials", en.GetProperty("code").GetString());
        Assert.Equal("invalid_credentials", ko.GetProperty("code").GetString());
        Assert.StartsWith("The username or password is incorrect.", en.GetProperty("detail").GetString());
        Assert.StartsWith("아이디 또는 비밀번호가 맞지 않습니다.", ko.GetProperty("detail").GetString());
        Assert.Equal("en", english.Content.Headers.ContentLanguage.Single());
    }

    [Fact]
    public async Task Languages_marked_q0_are_never_chosen()
    {
        // en;q=0은 "영어는 받지 않겠다"는 뜻이다. fr은 없으니 서버 기본 언어(ko)로 간다.
        var response = await LoginAsync("en;q=0, fr", "nobody", "whatever password");

        Assert.Equal("ko", response.Content.Headers.ContentLanguage.Single());
    }

    [Fact]
    public async Task Unknown_language_uses_server_default()
    {
        var response = await LoginAsync("fr-FR", "nobody", "whatever password");

        Assert.StartsWith("아이디 또는 비밀번호가 맞지 않습니다.", (await ProblemAsync(response)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Params_travel_with_the_code()
    {
        await _factory.CreateUserAsync("writer", "long enough password", locale: "en");
        var client = _factory.CreateClient();
        // 사용자 설정 언어(en)가 Accept-Language(ko)보다 앞선다.
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ko-KR");
        await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "writer", password = "long enough password", client = "web" });
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());

        var response = await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "long enough password", newPassword = "short" });

        var problem = await ProblemAsync(response);
        Assert.Equal("password_too_short", problem.GetProperty("code").GetString());
        Assert.Equal(8, problem.GetProperty("params").GetProperty("min").GetInt32());
        Assert.Equal("The password must be at least 8 characters.", problem.GetProperty("detail").GetString());
    }
}
