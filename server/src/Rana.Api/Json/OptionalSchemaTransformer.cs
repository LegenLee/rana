using System.Text.Json;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Rana.Api.Json;

// 2026-12-16 열거형의 값과 배열의 항목 타입도 적고, 받지 않는 필드는 문서에서 뺌.
/// <summary>
/// OpenAPI 문서에서 Optional&lt;T&gt;를 T의 스키마로 적는다. 변환기를 직접 단 타입은 문서 생성기가 모양을 몰라 빈 스키마(아무 값)가 되기 때문이다.
/// 참조 타입(string 등)은 null을 보내 지울 수 있으므로 null도 받는다고 적는다. 클라이언트는 이 문서에서 생성한다.
/// Optional&lt;JsonElement&gt;인 필드는 보내면 늘 400이므로(왜 안 되는지 알려 주려고 받아 둔 것이다) 문서에 적지 않는다.
/// </summary>
public sealed class OptionalSchemaTransformer : IOpenApiSchemaTransformer
{
    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        foreach (var property in context.JsonTypeInfo.Properties.Where(p => p.PropertyType == typeof(Optional<JsonElement>)))
        {
            schema.Properties?.Remove(property.Name);
        }

        var type = context.JsonTypeInfo.Type;
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Optional<>))
        {
            return;
        }

        var valueType = type.GetGenericArguments()[0];
        var inner = await context.GetOrCreateSchemaAsync(valueType, parameterDescription: null, cancellationToken);
        schema.Type = valueType.IsValueType ? inner.Type : inner.Type | JsonSchemaType.Null;
        schema.Format = inner.Format;
        schema.Enum = inner.Enum;
        schema.Items = inner.Items;
    }
}
