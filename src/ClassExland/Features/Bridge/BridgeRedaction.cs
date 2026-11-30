using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClassExland.Features.Bridge;

/// <summary>Web 响应与审计共用的脱敏规则；只处理输出，不改变命令原始参数。</summary>
public static class BridgeRedaction
{
    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "accesstoken", "refreshtoken", "password", "secret", "hmac", "hmacsecret",
        "credential", "credentials", "authorization", "apikey", "bearer", "bearertoken",
        "signature", "privatekey", "connectionstring", "cookie", "set-cookie"
    };

    private static readonly Regex SecretAssignment = new(
        @"(?i)\b(hmac(?:[_ -]?secret)?|bearer|authorization|access[_ -]?token|api[_ -]?key|token|signature)\s*[:=]\s*[^,\s;""'}]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BearerValue = new(
        @"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex UrlValue = new(
        @"(?i)https?://[^\s""'<>]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Ipv4Value = new(
        @"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsSensitiveKey(string? key)
    {
        if (key is null) return false;
        var normalized = key.Replace("-", "").Replace("_", "");
        return SensitiveKeys.Contains(normalized) ||
               normalized.EndsWith("token", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("secret", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("password", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("authorization", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("credential", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("credentials", StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeText(string? text, params string[] knownSecrets)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var result = text;
        foreach (var secret in knownSecrets.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
            result = result.Replace(secret, "***", StringComparison.Ordinal);

        var trimmed = result.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                return Sanitize(document.RootElement, knownSecrets).GetRawText();
            }
            catch (JsonException) { /* 非完整 JSON 时继续按文本规则脱敏 */ }
        }

        result = SecretAssignment.Replace(result, m => m.Groups[1].Value + "=***");
        result = BearerValue.Replace(result, "Bearer ***");
        result = UrlValue.Replace(result, "[服务器地址已隐藏]");
        result = Ipv4Value.Replace(result, "[服务器地址已隐藏]");
        return result;
    }

    /// <summary>将任意结果对象转换为已脱敏的 JSON；Web 边界只序列化此结果。</summary>
    public static JsonElement Sanitize(object? value, params string[] knownSecrets)
    {
        var element = value is JsonElement json
            ? json.Clone()
            : JsonSerializer.SerializeToElement(value, value?.GetType() ?? typeof(object), BridgeProtocol.Json);
        return SanitizeElement(element, knownSecrets);
    }

    private static JsonElement SanitizeElement(JsonElement element, IReadOnlyCollection<string> knownSecrets)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var output = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                    output[property.Name] = IsSensitiveKey(property.Name)
                        ? JsonSerializer.SerializeToElement("***")
                        : SanitizeElement(property.Value, knownSecrets);
                return JsonSerializer.SerializeToElement(output);
            }
            case JsonValueKind.Array:
                return JsonSerializer.SerializeToElement(element.EnumerateArray().Select(x => SanitizeElement(x, knownSecrets)).ToArray());
            case JsonValueKind.String:
                return JsonSerializer.SerializeToElement(SanitizeText(element.GetString(), knownSecrets.ToArray()));
            default:
                return element.Clone();
        }
    }
}
