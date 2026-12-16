using System.Net.Security;
using System.Security.Authentication;

namespace ClassExland.Features.Remote;

internal sealed class RemoteHttpClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly RemoteConfig _config;
    private readonly string _primaryServerUrl;

    public RemoteHttpClient(RemoteConfig cfg)
    {
        _config = cfg;
        _primaryServerUrl = cfg.ServerUrl;
        var primaryHost = Uri.TryCreate(cfg.ServerUrl, UriKind.Absolute, out var primaryUri)
            ? primaryUri.Host
            : "";
        var handler = new HttpClientHandler
        {
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        };
        // 教室机的系统代理常驻（软件已退出但注册表还在），直连是唯一稳定选择。
        switch ((cfg.ProxyMode ?? "off").Trim().ToLowerInvariant())
        {
            case "system":
                handler.UseProxy = true;
                break;
            case "url" when Uri.TryCreate(cfg.ProxyUrl, UriKind.Absolute, out var proxyUri):
                handler.UseProxy = true;
                handler.Proxy = new System.Net.WebProxy(proxyUri);
                break;
            default:
                handler.UseProxy = false;
                break;
        }
        handler.ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) =>
            RemoteCertificatePolicy.Validate(certificate, chain, errors, primaryHost, request.RequestUri?.Host);
        _http = new HttpClient(handler)
        {
            // 超时由 SendAsync 里每次请求的 linked CTS 控制（.cipx 下载需单独放宽到 >=120s）。
            // 不能改 HttpClient.Timeout：同一实例发送过请求后再改会抛 InvalidOperationException，
            // 而指令轮询循环会复用同一个客户端（见 RunCommandLoopAsync）。
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task<HttpResponseMessage> SendAsync(
        Func<string, HttpRequestMessage> requestFactory,
        CancellationToken ct,
        bool allowFailover = true)
    {
        var failures = new List<string>();
        var serverUrls = allowFailover
            ? RemoteEndpoints.GetServerUrls(_config)
            : RemoteEndpoints.GetServerUrls(_config).Take(1);
        foreach (var serverUrl in serverUrls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var request = requestFactory(serverUrl);
                // 更新包约 3 MB，经 CDN 下载常接近甚至超过 FetchTimeoutSeconds（默认 15 秒）。
                // 这里给 .cipx 单独放宽超时，避免下载成功一半被取消，误报"所有地址无法连接"。
                var isPackage = request.RequestUri?.AbsolutePath.EndsWith(".cipx", StringComparison.OrdinalIgnoreCase) == true;
                var attemptTimeout = isPackage
                    ? TimeSpan.FromSeconds(Math.Max(120, _config.FetchTimeoutSeconds))
                    : TimeSpan.FromSeconds(_config.FetchTimeoutSeconds);
                var fallbackHost = RemoteEndpoints.GetFallbackHost(serverUrl, _primaryServerUrl);
                if (!string.IsNullOrEmpty(fallbackHost))
                    request.Headers.Host = fallbackHost;
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(attemptTimeout);
                return await _http.SendAsync(request, attemptCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                failures.Add($"{serverUrl}: 请求超时");
            }
            catch (HttpRequestException ex)
            {
                failures.Add($"{serverUrl}: {ex.Message}");
            }
        }

        throw new HttpRequestException("所有远程服务器地址均无法连接：" + string.Join("；", failures));
    }

    public void Dispose() => _http.Dispose();
}
