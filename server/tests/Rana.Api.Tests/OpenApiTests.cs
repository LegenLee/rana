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

        // $ref를 따라가 실제 스키마를 읽는다.
        JsonElement Resolve(JsonElement node) => node.TryGetProperty("$ref", out var reference) ? schemas.GetProperty(reference.GetString()!.Split('/')[^1]) : node;

        JsonElement Property(string schema, string property) => Resolve(schemas.GetProperty(schema).GetProperty("properties").GetProperty(property));

        // type은 "string"이거나 ["string", "null"] 같은 배열이다.
        string[] TypeOf(string schema, string property)
        {
            var type = Property(schema, property).GetProperty("type");
            return type.ValueKind == JsonValueKind.Array ? [.. type.EnumerateArray().Select(t => t.GetString()!).Order()] : [type.GetString()!];
        }

        Assert.Equal(["null", "string"], TypeOf("UpdateUserRequest", "email"));
        Assert.Equal(["boolean"], TypeOf("UpdateUserRequest", "isAdmin"));
        Assert.Equal(["null", "string"], TypeOf("UpdateProfileRequest", "timeZone"));

        // null로 지울 수 있는 값 타입.
        Assert.Equal(["null", "string"], TypeOf("UpdateTaskRequest", "assigneeId"));
        Assert.Equal("uuid", Property("UpdateTaskRequest", "assigneeId").GetProperty("format").GetString());
        Assert.Equal("date", Property("UpdateTaskRequest", "dueDate").GetProperty("format").GetString());

        // 열거형의 값과 배열의 항목 타입.
        Assert.Equal(["todo", "in_progress", "done"], Property("UpdateStatusRequest", "category").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Contains("string", Resolve(Property("UpdateRoleRequest", "actions").GetProperty("items")).GetProperty("type").ToString());

        // 보내면 늘 400인 필드는 적지 않는다.
        Assert.All(
            new[] { ("UpdateTaskRequest", "statusId"), ("UpdateTaskRequest", "tagIds"), ("UpdateProjectRequest", "key"), ("UpdateRoleRequest", "isDefault") },
            field => Assert.False(schemas.GetProperty(field.Item1).GetProperty("properties").TryGetProperty(field.Item2, out _)));
    }
}
