using ClassExland.Features.Remote;
using ClassExland.Updater;

namespace ClassExland.Features.Update;

public static class PluginUpdateEndpoints
{
    public static string BuildUpdateUrl(RemoteConfig config, string serverUrl, string currentVersion)
    {
        var baseUrl = config.ManifestPath.EndsWith("manifest.php", StringComparison.OrdinalIgnoreCase)
            ? config.ManifestPath[..^"manifest.php".Length] + "update.php"
            : "/remote/update.php";
        var url = serverUrl.TrimEnd('/') + (baseUrl.StartsWith('/') ? baseUrl : "/" + baseUrl);
        url = Append(url, "device", config.DeviceName);
        url = Append(url, "current", currentVersion);
        url = Append(url, "channel", "stable");
        url = Append(url, "pluginId", UpdateProtocol.DefaultPluginId);
        return url;
    }

    /// <summary>
    /// downloadPath 必须拼到实际响应服务器（ActiveServerUrl 可为 IP）；downloadUrl 只取其路径，
    /// 不跟随远端重定向到其他域名，也不发送 Bearer。
    /// </summary>
    public static string BuildDownloadUrl(RemoteConfig config, string serverUrl, PluginUpdateManifest manifest)
    {
        string path;
        if (!string.IsNullOrWhiteSpace(manifest.DownloadPath))
        {
            path = manifest.DownloadPath.Trim();
            if (!path.StartsWith('/') || path.StartsWith("//") || path.Contains('\\')) throw new InvalidDataException("下载路径不安全。");
        }
        else
        {
            if (!Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
                throw new InvalidDataException("下载地址不安全。");
            path = uri.PathAndQuery;
        }
        return serverUrl.TrimEnd('/') + path;
    }

    private static string Append(string url, string key, string? value)
        => url + (url.Contains('?') ? "&" : "?") + key + "=" + Uri.EscapeDataString((value ?? "").Trim());
}
