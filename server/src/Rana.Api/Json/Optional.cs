using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rana.Api.Json;

/// <summary>
/// PATCH 요청의 필드 하나. 보내지 않았으면 HasValue가 false이고(그대로 둔다), null을 보냈으면 HasValue가 true이고 Value가 null이다(지운다).
/// JSON Merge Patch(RFC 7396)의 규칙이다. ASP.NET의 기본 JSON 읽기는 둘을 모두 null로 읽어 가를 수 없으므로 이 타입을 쓴다.
/// 요청 레코드에서는 생성자 매개변수가 아니라 init 속성으로 둔다 (빠진 필드가 HasValue false인 기본값으로 남는다).
/// </summary>
[JsonConverter(typeof(OptionalJsonConverterFactory))]
public readonly record struct Optional<T>(T Value)
{
    public bool HasValue { get; } = true;
}

public sealed class OptionalJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Optional<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(OptionalJsonConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;

    private sealed class OptionalJsonConverter<T> : JsonConverter<Optional<T>>
    {
        /// <summary>null도 이 변환기가 받아야 "null을 보냄"을 알 수 있다. T가 null을 받지 못하면(bool 등) 역직렬화가 실패해 400이 된다.</summary>
        public override bool HandleNull => true;

        public override Optional<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(JsonSerializer.Deserialize<T>(ref reader, options)!);

        public override void Write(Utf8JsonWriter writer, Optional<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }
}
