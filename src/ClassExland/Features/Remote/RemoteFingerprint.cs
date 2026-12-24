using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClassExland.Features.Remote;

/// <summary>
/// 配置指纹的规范化规则（1.1.0.4 起）：
/// 宿主在运行中会反复重写 Settings.json / ComponentsLayouts（切布局写 CurrentComponentConfig、Scale、Opacity；
/// 渲染后回写 LastWidthCache、IsActive、NameCache、GUID 大小写）。旧版按原始字节 SHA-256 判脏，
/// 把这些运行时噪音全当成「本机改动」自动上传待审。这里先做语义规范化再哈希：
///   1. JSON 解析后递归按键排序（数组顺序保留），统一格式/转义/空白；
///   2. 去掉运行时缓存/状态键：LastWidthCache / IsActive / NameCache；
///   3. GUID 字符串统一小写（宿主会按不同大小写写回组件 Id）；
///   4. core:Settings.json 仅保留 CoreConfigPolicy 的白名单键投影，并剔除布局模块自己维护的
///      运行时字段 CurrentComponentConfig / Scale / Opacity；
///   5. 非 JSON 文本退化为原文哈希。
/// </summary>
public static class RemoteFingerprint
{
    public const int SchemeVersion = 2;

    private static readonly HashSet<string> VolatileKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "LastWidthCache", "IsActive", "NameCache"
    };

    private static readonly HashSet<string> VolatileSettingKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "CurrentComponentConfig", "Scale", "Opacity"
    };

    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Normalize(string fileName, string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        try
        {
            var effective = text!;
            var isSettings = IsSettingsKey(fileName);
            if (isSettings)
                effective = CoreConfigPolicy.SanitizeSettingsForUpload(effective);
            var node = JsonNode.Parse(effective);
            if (node is null) return text!;
            var cleaned = Clean(node, stripSettingsRuntime: isSettings);
            return cleaned?.ToJsonString(CanonicalOptions) ?? "";
        }
        catch (JsonException)
        {
            return text!;
        }
        catch (InvalidOperationException)
        {
            return text!;
        }
    }

    public static string Hash(string fileName, string? text)
    {
        var normalized = Normalize(fileName, text);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    public static string HashText(string? text) => Hash("", text);

    public static bool Equal(string fileName, string? a, string? b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        return string.Equals(Hash(fileName, a), Hash(fileName, b), StringComparison.Ordinal);
    }

    private static bool IsSettingsKey(string fileName)
        => fileName.Equals(RemoteLocalSnapshot.CoreSettingsKey, StringComparison.OrdinalIgnoreCase)
           || fileName.EndsWith("/Settings.json", StringComparison.OrdinalIgnoreCase)
           || fileName.Equals("Settings.json", StringComparison.OrdinalIgnoreCase);

    private static JsonNode? Clean(JsonNode? node, bool stripSettingsRuntime = false)
    {
        switch (node)
        {
            case JsonObject obj:
            {
                var result = new JsonObject();
                foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (VolatileKeys.Contains(pair.Key)) continue;
                    if (stripSettingsRuntime && VolatileSettingKeys.Contains(pair.Key)) continue;
                    result[pair.Key] = Clean(pair.Value?.DeepClone());
                }
                return result;
            }
            case JsonArray arr:
            {
                var result = new JsonArray();
                foreach (var item in arr) result.Add(Clean(item?.DeepClone()));
                return result;
            }
            case JsonValue value:
            {
                if (value.TryGetValue<string>(out var text) &&
                    Guid.TryParseExact(text, "D", out var guid))
                    return JsonValue.Create(guid.ToString("D"));
                return value.DeepClone();
            }
            default:
                return null;
        }
    }

}
