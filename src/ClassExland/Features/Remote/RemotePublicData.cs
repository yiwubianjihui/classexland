using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClassExland.Features.Remote;

/// <summary>公开状态与错误消息的最后一道防线：按值脱敏，并删除所有敏感键。</summary>
public static class RemotePublicData
{
    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "authorization", "proxyAuthorization", "cookie", "setCookie",
        "bearer", "bearerToken", "token", "accessToken", "refreshToken", "apiToken",
        "hmac", "hmacSecret", "secret", "password", "credential", "credentials", "privateKey"
    };

    private static readonly string[] SecretPrefixes =
    {
        "Bearer ", "Basic ", "X-ClassExland-Signature:", "token=", "access_token=", "password="
    };

    public static string Redact(string? text, RemoteConfig? config = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = text;
        foreach (var secret in new[]
                 {
                     config?.BearerToken, config?.HmacSecret, config?.Loopback?.Token
                 }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal))
        {
            result = result.Replace(secret!, "[REDACTED]", StringComparison.OrdinalIgnoreCase);
        }

        foreach (var prefix in SecretPrefixes)
        {
            var start = 0;
            while ((start = result.IndexOf(prefix, start, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var valueStart = start + prefix.Length;
                var end = valueStart;
                while (end < result.Length && !char.IsWhiteSpace(result[end]) && result[end] is not (';' or '&' or ',' or '"' or '\'')) end++;
                if (end == valueStart)
                {
                    start = valueStart;
                    continue;
                }
                result = result[..valueStart] + "[REDACTED]" + result[end..];
                start = valueStart + "[REDACTED]".Length;
            }
        }

        // 协议错误、异常消息或旧服务端响应都可能夹带 key=value 形式的凭据。
        result = System.Text.RegularExpressions.Regex.Replace(result,
            "(?i)\\b(bearer|token|access_token|refresh_token|api_token|hmac|hmac_secret|secret|password|credential|authorization)\\b\\s*[:=]\\s*[^\\s,;&\"']+",
            "$1=[REDACTED]");
        return result;
    }

    public static JsonElement SanitizeElement(JsonElement value)
    {
        var node = SanitizeNode(value);
        return node is null
            ? JsonSerializer.SerializeToElement<object?>(null, RemoteJson.Options)
            : JsonSerializer.SerializeToElement(node);
    }

    private static JsonNode? SanitizeNode(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonObject();
                foreach (var property in value.EnumerateObject())
                {
                    if (IsSensitiveKey(property.Name)) continue;
                    var sanitized = SanitizeNode(property.Value);
                    if (sanitized is not null) obj[property.Name] = sanitized;
                }
                return obj;
            case JsonValueKind.Array:
                var array = new JsonArray();
                foreach (var item in value.EnumerateArray())
                {
                    var sanitized = SanitizeNode(item);
                    if (sanitized is not null) array.Add(sanitized);
                }
                return array;
            case JsonValueKind.String:
                return JsonValue.Create(Redact(value.GetString()));
            default:
                return JsonNode.Parse(value.GetRawText());
        }
    }

    /// <summary>序列化任意 DTO 后再次过滤，避免将来新增状态字段时意外暴露 secret 命名字段。</summary>
    public static JsonElement SanitizeObject(object? value, RemoteConfig? config = null)
    {
        if (value is null) return JsonSerializer.SerializeToElement<object?>(null, RemoteJson.Options);
        if (value is JsonElement element)
        {
            var sanitizedElement = SanitizeNode(element);
            sanitizedElement = config is null ? sanitizedElement : RedactNodeSecrets(sanitizedElement, config);
            return sanitizedElement is null
                ? JsonSerializer.SerializeToElement<object?>(null, RemoteJson.Options)
                : JsonSerializer.SerializeToElement(sanitizedElement);
        }

        var json = JsonSerializer.SerializeToElement(value, value.GetType(), RemoteJson.Options);
        var sanitized = SanitizeNode(json);
        if (sanitized is not null && config is not null)
        {
            sanitized = RedactNodeSecrets(sanitized, config);
        }
        return sanitized is null
            ? JsonSerializer.SerializeToElement<object?>(null, RemoteJson.Options)
            : JsonSerializer.SerializeToElement(sanitized);
    }

    private static JsonNode? RedactNodeSecrets(JsonNode? node, RemoteConfig config)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
            return JsonValue.Create(Redact(text, config));
        if (node is JsonObject obj)
        {
            foreach (var pair in obj.ToArray())
            {
                var next = RedactNodeSecrets(pair.Value, config);
                if (next is null) obj.Remove(pair.Key);
                else obj[pair.Key] = next;
            }
        }
        else if (node is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
            {
                var next = RedactNodeSecrets(array[i], config);
                if (next is null) array.RemoveAt(i--);
                else array[i] = next;
            }
        }
        return node;
    }

    public static bool IsSensitiveKey(string key)
    {
        if (SensitiveKeys.Contains(key)) return true;
        var normalized = key.Replace("_", "").Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        return normalized is "bearertoken" or "hmacsecret" or "apikey" or "privatekey"
            || normalized.EndsWith("token", StringComparison.Ordinal)
            || normalized.EndsWith("secret", StringComparison.Ordinal)
            || normalized.EndsWith("password", StringComparison.Ordinal)
            || normalized.EndsWith("authorization", StringComparison.Ordinal)
            || normalized.EndsWith("credential", StringComparison.Ordinal)
            || normalized.EndsWith("credentials", StringComparison.Ordinal);
    }
}
