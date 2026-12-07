using System.Net.Http.Json;

namespace Rana.Api.Tests;

public sealed class ServerInfoTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task ApiInfo_reports_v1()
    {
        using var client = _factory.CreateClient();

        var info = await client.GetFromJsonAsync<ServerInfo>("/api/info");

        Assert.NotNull(info);
        Assert.Contains("v1", info.ApiVersions);
        Assert.False(string.IsNullOrEmpty(info.ServerVersion));
    }
}
