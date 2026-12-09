using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rana.Api.Localization;

/// <summary>
/// 저장소 루트 locales/*.json을 읽은 문구 모음. 웹과 같은 파일이라 같은 키는 화면과 API에서 같은 문구가 된다.
/// 키는 점으로 이은 경로(errors.invalid_credentials), 자리 표시자는 {name} 한 가지다.
/// </summary>
public sealed partial class MessageCatalog
{
    /// <summary>요청한 언어와 서버 기본 언어에 모두 문구가 없을 때 마지막으로 찾는 언어.</summary>
    public const string FallbackLocale = "en";

    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _messages;

    public MessageCatalog(string defaultLocale)
    {
        _messages = LoadEmbedded().ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        // 빌드할 때 locales/가 없었으면 모든 문구가 키 그대로 나가게 되므로, 조용히 넘어가지 않고 시작할 때 멈춘다.
        if (!_messages.ContainsKey(FallbackLocale))
        {
            throw new InvalidOperationException("locales/*.json is not embedded in the executable. Include the repository root's locales/ in the build context.");
        }

        DefaultLocale = Resolve(defaultLocale) ?? FallbackLocale;
    }

    public string DefaultLocale { get; }

    public IEnumerable<string> Locales => _messages.Keys;

    public IReadOnlyCollection<string> KeysOf(string locale) => _messages[locale].Keys;

    /// <summary>"ko-KR"처럼 지역이 붙은 값도 받아, 문구가 있는 언어("ko")로 맞춘다. 없으면 null.</summary>
    public string? Resolve(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return null;
        }

        if (_messages.ContainsKey(locale))
        {
            return _messages.Keys.First(k => string.Equals(k, locale, StringComparison.OrdinalIgnoreCase));
        }

        var language = locale.Split('-', '_')[0];
        return _messages.Keys.FirstOrDefault(k => string.Equals(k, language, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>요청한 언어 → 서버 기본 언어 → 영어 순서로 찾고, 어디에도 없으면 키를 그대로 돌려준다.</summary>
    public string Get(string locale, string key, IReadOnlyDictionary<string, object>? parameters = null)
    {
        foreach (var candidate in new[] { Resolve(locale), DefaultLocale, FallbackLocale })
        {
            if (candidate is not null && _messages.TryGetValue(candidate, out var table) && table.TryGetValue(key, out var text))
            {
                return Format(text, parameters);
            }
        }

        return key;
    }

    /// <summary>
    /// 자리 표시자에는 숫자와 문자열만 들어가므로 InvariantCulture로 채운다. 문화권 데이터가 없는
    /// invariant 모드(Alpine, chiseled 이미지)에서는 CultureInfo.GetCultureInfo("ko")가 예외를 던지기 때문이다.
    /// </summary>
    private static string Format(string text, IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is not { Count: > 0 })
        {
            return text;
        }

        return Placeholder().Replace(text, match =>
            parameters.TryGetValue(match.Groups[1].Value, out var value)
                ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                : match.Value);
    }

    [GeneratedRegex(@"\{([A-Za-z0-9_]+)\}")]
    private static partial Regex Placeholder();

    private static Dictionary<string, FrozenDictionary<string, string>> LoadEmbedded()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var catalogs = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("locales/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var document = JsonDocument.Parse(stream);
            var flat = new Dictionary<string, string>(StringComparer.Ordinal);
            Flatten(document.RootElement, prefix: null, flat);
            catalogs[Path.GetFileNameWithoutExtension(name)] = flat.ToFrozenDictionary(StringComparer.Ordinal);
        }

        return catalogs;
    }

    private static void Flatten(JsonElement element, string? prefix, Dictionary<string, string> into)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix is null ? property.Name : $"{prefix}.{property.Name}";
            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                Flatten(property.Value, key, into);
            }
            else if (property.Value.ValueKind == JsonValueKind.String)
            {
                into[key] = property.Value.GetString()!;
            }
        }
    }
}
