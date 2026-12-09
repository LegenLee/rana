using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Auth;

namespace Rana.Api.Tests;

/// <summary>
/// 모든 API 엔드포인트가 정해진 셋 중 하나인지 본다: 익명 허용, 비밀번호 변경 전 허용, 그 밖(인증과 필터를 모두 가짐).
/// 새 엔드포인트에서 인가나 필터를 빠뜨리는 것을 막는 가장 싼 방어다. 목록이 낡아도(목록에 있는데 엔드포인트가 없음) 실패한다.
/// </summary>
public sealed class EndpointInventoryTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static readonly string[] Anonymous =
    [
        "POST /api/v1/auth/login",
        "POST /api/v1/auth/refresh",
        "GET /api/info",
    ];

    private static readonly string[] BeforePasswordChange =
    [
        "GET /api/v1/me",
        "PATCH /api/v1/me",
        "POST /api/v1/auth/change-password",
        "POST /api/v1/auth/logout",
        "GET /api/v1/auth/csrf",
    ];

    private sealed record Api(string Key, string Method, string Path, EndpointMetadataCollection Metadata);

    private List<Api> Endpoints()
    {
        _ = _factory.CreateClient();
        return
        [
            .. _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
                .OfType<RouteEndpoint>()
                // 그룹 안에 빈 경로로 등록하면 "/api/v1/me/"처럼 끝에 /가 붙는다. 요청 경로와 같게 뗀다.
                .Select(e => (Endpoint: e, Path: "/" + e.RoutePattern.RawText!.Trim('/')))
                .Where(e => e.Path.StartsWith("/api/", StringComparison.Ordinal))
                .SelectMany(e => (e.Endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])
                    .Select(method => new Api($"{method} {e.Path}", method, e.Path, e.Endpoint.Metadata))),
        ];
    }

    private static bool RequiresAuthentication(Api api) =>
        api.Metadata.GetOrderedMetadata<IAuthorizeData>().Any() && api.Metadata.GetMetadata<IAllowAnonymous>() is null;

    [Fact]
    public void The_lists_name_only_endpoints_that_exist()
    {
        var keys = Endpoints().Select(e => e.Key).ToHashSet();

        Assert.All(Anonymous.Concat(BeforePasswordChange), key => Assert.Contains(key, keys));
    }

    [Fact]
    public void Anonymous_endpoints_are_exactly_the_listed_ones()
    {
        var anonymous = Endpoints().Where(e => !RequiresAuthentication(e)).Select(e => e.Key).Order();

        Assert.Equal(Anonymous.Order(), anonymous);
    }

    [Fact]
    public void Every_signed_in_endpoint_has_its_filters()
    {
        Assert.All(Endpoints().Where(e => !Anonymous.Contains(e.Key)), api =>
        {
            Assert.True(RequiresAuthentication(api), $"{api.Key} must require authentication");
            if (api.Method != "GET")
            {
                Assert.True(api.Metadata.GetMetadata<CsrfProtectedMetadata>() is not null, $"{api.Key} changes state and must check CSRF");
            }

            var passwordGate = api.Metadata.GetMetadata<PasswordChangeRequiredMetadata>() is not null;
            Assert.True(passwordGate != BeforePasswordChange.Contains(api.Key), $"{api.Key} must {(passwordGate ? "not " : "")}be blocked before the password is changed");

            if (api.Path.StartsWith("/api/v1/admin/", StringComparison.Ordinal))
            {
                Assert.True(api.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == Policies.Admin), $"{api.Key} must require an administrator");
            }
        });
    }
}
