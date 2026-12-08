using System.Net;
using System.Text.Json;

namespace Rana.Api.Tests;

/// <summary>
/// OpenAPI 문서 (/openapi/v1.json, 개발 환경에서만). 웹과 MCP 서버의 API 클라이언트를 여기서 생성하므로,
/// 문서가 만들어지는지와 PATCH 요청의 필드 타입이 바르게 적히는지 본다.
/// </summary>
public sealed class OpenApiTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Patch_fields_are_described_with_their_value_types()
    {
        var response = await _factory.CreateClient().GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        // $ref를 따라가 실제 스키마의 type을 읽는다. type은 "string"이거나 ["string", "null"] 같은 배열이다.
        string[] TypeOf(string schema, string property)
        {
            var node = schemas.GetProperty(schema).GetProperty("properties").GetProperty(property);
            if (node.TryGetProperty("$ref", out var reference))
            {
                node = schemas.GetProperty(reference.GetString()!.Split('/')[^1]);
            }

            var type = node.GetProperty("type");
            return type.ValueKind == JsonValueKind.Array ? [.. type.EnumerateArray().Select(t => t.GetString()!).Order()] : [type.GetString()!];
        }

        Assert.Equal(["null", "string"], TypeOf("UpdateUserRequest", "email"));
        Assert.Equal(["boolean"], TypeOf("UpdateUserRequest", "isAdmin"));
        Assert.Equal(["null", "string"], TypeOf("UpdateProfileRequest", "timeZone"));
    }
}
