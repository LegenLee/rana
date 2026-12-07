using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Rana.Api.Tests;

public sealed class ServerInfoTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task ApiInfo_reports_v1()
    {
        using var client = factory.CreateClient();

        var info = await client.GetFromJsonAsync<ServerInfo>("/api/info");

        Assert.NotNull(info);
        Assert.Contains("v1", info.ApiVersions);
        Assert.False(string.IsNullOrEmpty(info.ServerVersion));
    }
}
