using System.Text.RegularExpressions;

namespace ClassExland.Features.Remote;

/// <summary>设置页专用脱敏：状态、异常与版本 diff 都不得回显服务器地址或凭据。</summary>
public static class RemoteSettingsRedaction
{
    private static readonly Regex UrlPattern = new(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Ipv4Pattern = new(@"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])", RegexOptions.Compiled);
    private static readonly Regex SensitiveJsonPattern = new(
        @"(?i)""(?<key>bearerToken|token|hmacSecret|secret|password|authorization|serverUrl|activeServerUrl|backupServerUrls)""\s*:\s*""(?:\\.|[^""])*""",
        RegexOptions.Compiled);

    public static string Sanitize(string? text, RemoteConfig? config = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var result = RemotePublicData.Redact(text, config);
        if (config is not null)
        {
            foreach (var address in RemoteEndpoints.GetServerUrls(config))
                result = result.Replace(address, "[服务器地址已隐藏]", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(config.ServerUrl))
                result = result.Replace(config.ServerUrl, "[服务器地址已隐藏]", StringComparison.OrdinalIgnoreCase);
        }

        result = SensitiveJsonPattern.Replace(result, match =>
        {
            var key = match.Groups["key"].Value;
            var marker = key.Contains("server", StringComparison.OrdinalIgnoreCase)
                ? "[服务器地址已隐藏]"
                : "[敏感配置已隐藏]";
            return $"\"{key}\":\"{marker}\"";
        });
        result = UrlPattern.Replace(result, "[服务器地址已隐藏]");
        result = Ipv4Pattern.Replace(result, "[服务器地址已隐藏]");
        return result;
    }
}
