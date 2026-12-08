using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Rana.Api.Json;

/// <summary>
/// OpenAPI 문서에서 Optional&lt;T&gt;를 T의 스키마로 적는다. 변환기를 직접 단 타입은 문서 생성기가 모양을 몰라 빈 스키마(아무 값)가 되기 때문이다.
/// 참조 타입(string 등)은 null을 보내 지울 수 있으므로 null도 받는다고 적는다. 클라이언트는 이 문서에서 생성한다.
/// </summary>
public sealed class OptionalSchemaTransformer : IOpenApiSchemaTransformer
{
    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var type = context.JsonTypeInfo.Type;
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Optional<>))
        {
            return;
        }

        var valueType = type.GetGenericArguments()[0];
        var inner = await context.GetOrCreateSchemaAsync(valueType, parameterDescription: null, cancellationToken);
        schema.Type = valueType.IsValueType ? inner.Type : inner.Type | JsonSchemaType.Null;
        schema.Format = inner.Format;
    }
}
