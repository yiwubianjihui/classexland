using System.Net;

namespace ClassExland.Features.Remote;

public static class RemoteEndpoints
{
    public static IReadOnlyList<string> GetServerUrls(RemoteConfig cfg)
    {
        var urls = new List<string>();
        Add(urls, cfg.ActiveServerUrl);
        Add(urls, cfg.ServerUrl);
        foreach (var backup in cfg.BackupServerUrls ?? new List<string>())
            Add(urls, backup);
        return urls;
    }

    public static string BuildManifestUrl(RemoteConfig cfg, string serverUrl, bool listDevices = false)
    {
        var url = Build(serverUrl, cfg.ManifestPath);
        if (listDevices) url = AppendQuery(url, "list=1");
        return AppendQuery(url, "device", cfg.DeviceName);
    }

    public static string BuildUploadUrl(RemoteConfig cfg, string serverUrl)
    {
        var url = Build(serverUrl, cfg.UploadPath);
        return AppendQuery(url, "device", cfg.DeviceName);
    }

    public static string BuildCommandUrl(RemoteConfig cfg, string serverUrl)
    {
        var path = cfg.ManifestPath.EndsWith("manifest.php", StringComparison.OrdinalIgnoreCase)
            ? cfg.ManifestPath[..^"manifest.php".Length] + "command.php"
            : "/remote/command.php";
        var url = Build(serverUrl, path);
        return AppendQuery(url, "device", cfg.DeviceName);
    }

    public static string BuildVersionApiUrl(RemoteConfig cfg, string serverUrl, string resource,
        IReadOnlyDictionary<string, string?>? query = null)
    {
        var path = cfg.ManifestPath.EndsWith("manifest.php", StringComparison.OrdinalIgnoreCase)
            ? cfg.ManifestPath[..^"manifest.php".Length] + "api.php"
            : "/remote/api.php";
        var url = Build(serverUrl, path);
        url = AppendQuery(url, "resource", resource);
        if (!string.IsNullOrWhiteSpace(cfg.DeviceName))
            url = AppendQuery(url, "device", cfg.DeviceName);
        if (query is not null)
            foreach (var pair in query)
                if (!string.IsNullOrWhiteSpace(pair.Value))
                    url = AppendQuery(url, pair.Key, pair.Value);
        return url;
    }

    /// <summary>
    /// 底层 HTTP 连接的可复用键：服务器地址、代理与超时任一变化都必须重建客户端
    /// （证书校验与 Host 回退绑定主域名，代理/超时在构造时固定）。相同则可复用 keep-alive 连接。
    /// </summary>
    public static string ConnectionKey(RemoteConfig cfg)
        => string.Join("|",
            cfg.ServerUrl ?? "",
            cfg.ActiveServerUrl ?? "",
            string.Join(",", cfg.BackupServerUrls ?? new List<string>()),
            (cfg.ProxyMode ?? "").Trim().ToLowerInvariant(),
            cfg.ProxyUrl ?? "",
            cfg.FetchTimeoutSeconds.ToString());

    public static string? GetFallbackHost(string serverUrl, string primaryServerUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var backup)
            || !Uri.TryCreate(primaryServerUrl, UriKind.Absolute, out var primary))
            return null;
        if (!IPAddress.TryParse(backup.Host.Trim('[', ']'), out _)) return null;
        if (IPAddress.TryParse(primary.Host.Trim('[', ']'), out _)) return null;
        return primary.Authority;
    }

    private static void Add(ICollection<string> urls, string? raw)
    {
        var url = (raw ?? "").Trim().TrimEnd('/');
        if (url.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return;
        if (urls.Contains(url, StringComparer.OrdinalIgnoreCase)) return;
        urls.Add(url);
    }

    private static string Build(string serverUrl, string path)
        => serverUrl.TrimEnd('/') + (path.StartsWith('/') ? path : "/" + path);

    private static string AppendQuery(string url, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return url;
        return AppendQuery(url, key + "=" + Uri.EscapeDataString(value.Trim()));
    }

    private static string AppendQuery(string url, string query)
        => url + (url.Contains('?') ? "&" : "?") + query;
}
