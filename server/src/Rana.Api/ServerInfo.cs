using System.Reflection;

namespace Rana.Api;

/// <summary>
/// GET /api/info 응답. 클라이언트는 연결할 때 이것을 보고 업데이트를 안내하거나, 서버에 없는 기능을 숨긴다.
/// </summary>
public sealed record ServerInfo(
    string ServerVersion,
    IReadOnlyList<string> ApiVersions,
    IReadOnlyDictionary<string, string> MinClientVersions,
    IReadOnlyList<string> Features)
{
    public static ServerInfo Current { get; } = new(
        ServerVersion: typeof(ServerInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
        ApiVersions: ["v1"],
        MinClientVersions: new Dictionary<string, string>(),
        Features: []);
}
