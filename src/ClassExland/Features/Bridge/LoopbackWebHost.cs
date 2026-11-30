using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClassExland.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Bridge;

/// <summary>
/// 仅监听 127.0.0.1 的轻量管理页，与 CLI 共用 ICommandDispatcher。
/// 需携带桥令牌（?token= 或 Authorization: Bearer），由 web.start / web.stop 控制。
/// 默认不随插件自动启动。
/// </summary>
public sealed class LoopbackWebHost : BackgroundService
{
    private readonly BridgeEndpoint _endpoint;
    private readonly CommandDispatcher _dispatcher;
    private readonly ILogger<LoopbackWebHost> _logger;
    private readonly string _token;
    private HttpListener? _listener;
    private CancellationTokenSource? _loopCts;
    private volatile bool _running;
    private int _port;
    private string _url = "";

    public LoopbackWebHost(BridgeEndpoint endpoint, CommandDispatcher dispatcher, ILogger<LoopbackWebHost> logger)
    {
        _endpoint = endpoint;
        _dispatcher = dispatcher;
        _logger = logger;
        // 只在构造时取一次令牌，避免每次 HTTP 请求都进 lock；Ensure() 首次会生成端点文档
        _token = endpoint.Ensure().Token;
    }

    public bool IsRunning => _running;
    public string Url => _url;
    public int Port => _port;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Stop();
        }
    }

    public async Task<string> StartAsync(int preferredPort = 18765, CancellationToken ct = default)
    {
        if (_running) return _url;

        var port = await FindFreePortAsync(preferredPort, ct).ConfigureAwait(false);
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        _listener = listener;
        _port = port;
        _url = $"http://127.0.0.1:{port}/?token={Uri.EscapeDataString(_endpoint.Ensure().Token)}";

        var doc = _endpoint.Ensure();
        doc.WebPort = port;
        doc.WebUrl = _url;
        BridgeEndpointRefresh();

        _running = true;
        _loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = Task.Run(() => LoopAsync(_loopCts.Token), _loopCts.Token);
        _logger.LogInformation("Loopback 管理页已启动: 127.0.0.1:{Port}", _port);
        return _url;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        try
        {
            _loopCts?.Cancel();
            _listener?.Stop();
            _listener?.Close();
        }
        catch { /* ignore */ }
        finally
        {
            _listener = null;
            _loopCts?.Dispose();
            _loopCts = null;
        }
        try
        {
            var doc = _endpoint.Ensure();
            doc.WebPort = 0;
            doc.WebUrl = null;
            BridgeEndpointRefresh();
        }
        catch { /* ignore */ }
        _logger.LogInformation("Loopback 管理页已停止");
    }

    private void BridgeEndpointRefresh()
    {
        // 将最新 Web 状态刷新到发现文件，供 CLI web status 读取
        var path = BridgeEndpoint.DiscoverFilePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var doc = _endpoint.Ensure();
        FileStore.WriteAtomic(path, JsonSerializer.Serialize(doc, BridgeProtocol.Json));
    }

    private static Task<int> FindFreePortAsync(int preferred, CancellationToken ct)
    {
        for (var p = preferred; p < preferred + 100; p++)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsPortInUse(p)) return Task.FromResult(p);
        }
        return Task.FromResult(0);
    }

    private static bool IsPortInUse(int port)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            var result = client.BeginConnect("127.0.0.1", port, null, null);
            using (result.AsyncWaitHandle) return result.AsyncWaitHandle.WaitOne(100) && client.Connected;
        }
        catch { return false; }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (_running && !ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener!.GetContextAsync().ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx, ct), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            if (!IsLoopbackRequest(ctx.Request))
            {
                await RespondAsync(ctx, 403, "{\"error\":\"forbidden\"}", "application/json").ConfigureAwait(false);
                return;
            }

            var headerToken = ctx.Request.Headers["Authorization"];
            if (headerToken?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true)
                headerToken = headerToken[7..];
            var token = ctx.Request.QueryString["token"] ?? headerToken;
            if (token is null || token.Length != _token.Length ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_token)))
            {
                await RespondAsync(ctx, 403, "{\"error\":\"forbidden\"}", "application/json").ConfigureAwait(false);
                return;
            }

            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            if ((path is "/api/status" or "/api/duty" or "/api/profiles" or "/api/commands" or
                 "/api/versions" or "/api/remote" or "/" or "/index.html") &&
                !string.Equals(ctx.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                await RespondAsync(ctx, 405, "{\"error\":\"method not allowed\"}", "application/json").ConfigureAwait(false);
                return;
            }
            switch (path)
            {
                case "/api/status":
                    await RunCommandAsync(ctx, CommandNames.Status, new Dictionary<string, string?>(), ct).ConfigureAwait(false);
                    return;
                case "/api/duty":
                    await RunCommandAsync(ctx, CommandNames.Duty.Show, new Dictionary<string, string?>(), ct).ConfigureAwait(false);
                    return;
                case "/api/profiles":
                    await RunCommandAsync(ctx, CommandNames.Profile.List, new Dictionary<string, string?>(), ct).ConfigureAwait(false);
                    return;
                case "/api/commands":
                    await RunCommandAsync(ctx, CommandNames.Web.Commands, new Dictionary<string, string?>(), ct).ConfigureAwait(false);
                    return;
                case "/api/versions":
                    await RunCommandAsync(ctx, CommandNames.Config.Versions, new Dictionary<string, string?>(), ct).ConfigureAwait(false);
                    return;
                case "/api/remote":
                    await RunCommandAsync(ctx, CommandNames.Remote.Status, new Dictionary<string, string?>(), ct).ConfigureAwait(false);
                    return;
                case "/api/profile/switch" when IsPost(ctx.Request):
                {
                    var args = await ReadArgsAsync(ctx, ct).ConfigureAwait(false);
                    var name = FirstNonEmpty(args, "to", "name", "profile");
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        await RespondAsync(ctx, 400, "{\"error\":\"missing to/name\"}", "application/json").ConfigureAwait(false);
                        return;
                    }
                    args["to"] = name;
                    var confirm = IsTruthy(FirstNonEmpty(args, "confirm"));
                    await RunCommandAsync(ctx, CommandNames.Profile.Switch, args, ct,
                        apply: confirm, dryRun: !confirm).ConfigureAwait(false);
                    return;
                }
                case "/api/sync" when IsPost(ctx.Request):
                {
                    var args = await ReadArgsAsync(ctx, ct).ConfigureAwait(false);
                    var dryRun = IsTruthy(FirstNonEmpty(args, "dryRun", "dry_run"));
                    await RunCommandAsync(ctx, CommandNames.Remote.Sync, args, ct,
                        apply: !dryRun, dryRun: dryRun).ConfigureAwait(false);
                    return;
                }
                case "/api/upload" when IsPost(ctx.Request):
                {
                    var args = await ReadArgsAsync(ctx, ct).ConfigureAwait(false);
                    var dryRun = IsTruthy(FirstNonEmpty(args, "dryRun", "dry_run"));
                    var confirm = IsTruthy(FirstNonEmpty(args, "confirm"));
                    await RunCommandAsync(ctx, CommandNames.Remote.Upload, args, ct,
                        apply: !dryRun && confirm, dryRun: dryRun || !confirm).ConfigureAwait(false);
                    return;
                }
                case "/api/command" when IsPost(ctx.Request):
                {
                    var body = await ReadBodyAsync(ctx, ct).ConfigureAwait(false);
                    JsonDocument requestDoc;
                    try { requestDoc = JsonDocument.Parse(body); }
                    catch (JsonException)
                    {
                        await RespondAsync(ctx, 400, "{\"error\":\"invalid json\"}", "application/json").ConfigureAwait(false);
                        return;
                    }
                    using (requestDoc)
                    {
                        if (requestDoc.RootElement.ValueKind != JsonValueKind.Object)
                        {
                            await RespondAsync(ctx, 400, "{\"error\":\"bad request\"}", "application/json").ConfigureAwait(false);
                            return;
                        }
                        var command = ReadJsonString(requestDoc.RootElement, "command");
                        if (string.IsNullOrWhiteSpace(command))
                        {
                            await RespondAsync(ctx, 400, "{\"error\":\"missing command\"}", "application/json").ConfigureAwait(false);
                            return;
                        }
                        var apply = ReadJsonBool(requestDoc.RootElement, "apply") ?? false;
                        var dryRun = ReadJsonBool(requestDoc.RootElement, "dryRun", "dry_run") ?? false;
                        if (apply && dryRun)
                        {
                            await RespondAsync(ctx, 400, "{\"error\":\"apply and dryRun are mutually exclusive\"}", "application/json").ConfigureAwait(false);
                            return;
                        }
                        var args = ReadCommandArgs(requestDoc.RootElement);
                        // Source 永远由服务端固定为 web，避免调用方伪造审计来源。
                        await RunCommandAsync(ctx, command, args, ct, apply, dryRun).ConfigureAwait(false);
                    }
                    return;
                }
                case "/api/command":
                    await RespondAsync(ctx, 405, "{\"error\":\"method not allowed\"}", "application/json").ConfigureAwait(false);
                    return;
                case "/":
                case "/index.html":
                    await RespondAsync(ctx, 200, LoopbackWebPage.Build(), "text/html; charset=utf-8").ConfigureAwait(false);
                    return;
                default:
                    await RespondAsync(ctx, 404, "{\"error\":\"not found\"}", "application/json").ConfigureAwait(false);
                    return;
            }
        }
        catch (JsonException)
        {
            try { await RespondAsync(ctx, 400, "{\"error\":\"invalid json\"}", "application/json").ConfigureAwait(false); } catch { /* ignore */ }
        }
        catch (InvalidDataException)
        {
            try { await RespondAsync(ctx, 413, "{\"error\":\"request too large\"}", "application/json").ConfigureAwait(false); } catch { /* ignore */ }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* shutdown */ }
        catch (Exception ex)
        {
            _logger.LogWarning("处理管理页请求失败 {ErrorType}: {Error}", ex.GetType().Name, BridgeRedaction.SanitizeText(ex.Message, _token));
            try { await RespondAsync(ctx, 500, "{\"error\":\"internal\"}", "application/json").ConfigureAwait(false); } catch { /* ignore */ }
        }
    }

    private async Task RunCommandAsync(HttpListenerContext ctx, string command, IReadOnlyDictionary<string, string?> args, CancellationToken ct, bool apply = false, bool dryRun = true)
    {
        var result = await _dispatcher.ExecuteWebAsync(
            new CommandRequest(command, args, "web", apply, dryRun), ct).ConfigureAwait(false);
        var json = JsonSerializer.Serialize(new BridgeResponse(
            result.Ok,
            BridgeRedaction.SanitizeText(result.Message, _token),
            BridgeRedaction.Sanitize(result.Data, _token)), BridgeProtocol.Json);
        await RespondAsync(ctx, 200, json, "application/json").ConfigureAwait(false);
    }

    private static bool IsPost(HttpListenerRequest request)
        => string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopbackRequest(HttpListenerRequest request)
    {
        var host = request.Headers["Host"];
        if (string.IsNullOrWhiteSpace(host) || !Uri.TryCreate("http://" + host, UriKind.Absolute, out var uri))
            return false;
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(uri.Host, out var address) && IPAddress.IsLoopback(address);
    }

    private static async Task<string> ReadBodyAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        const int maxBytes = 128 * 1024;
        if (ctx.Request.ContentLength64 > maxBytes) throw new InvalidDataException();
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8, false, 1024, leaveOpen: true);
        var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        if (Encoding.UTF8.GetByteCount(body) > maxBytes) throw new InvalidDataException();
        return body;
    }

    private static Dictionary<string, string?> ReadCommandArgs(JsonElement root)
    {
        var args = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!TryGetJsonProperty(root, "args", out var node) || node.ValueKind == JsonValueKind.Null) return args;
        if (node.ValueKind != JsonValueKind.Object) throw new JsonException("args must be an object");
        foreach (var property in node.EnumerateObject())
        {
            if (property.Name.Equals("token", StringComparison.OrdinalIgnoreCase)) continue;
            args[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => property.Value.ToString(),
                JsonValueKind.Null => null,
                _ => property.Value.GetRawText()
            };
        }
        return args;
    }

    private static string? ReadJsonString(JsonElement element, string name)
        => TryGetJsonProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? ReadJsonBool(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (TryGetJsonProperty(element, name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return value.GetBoolean();
        return null;
    }

    private static bool TryGetJsonProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(name, out value)) return true;
            foreach (var property in element.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
        }
        value = default;
        return false;
    }

    /// <summary>从 query string 与可选 JSON body 合并参数；body 优先。token 不进入命令参数。</summary>
    private static async Task<Dictionary<string, string?>> ReadArgsAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var args = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string? key in ctx.Request.QueryString.AllKeys)
        {
            if (string.IsNullOrEmpty(key) || key.Equals("token", StringComparison.OrdinalIgnoreCase)) continue;
            args[key] = ctx.Request.QueryString[key];
        }

        var body = await ReadBodyAsync(ctx, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body)) return args;
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("body must be an object");
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Name.Equals("token", StringComparison.OrdinalIgnoreCase)) continue;
            args[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => prop.Value.ToString(),
                JsonValueKind.Null => null,
                _ => prop.Value.GetRawText()
            };
        }
        return args;
    }

    private static string? FirstNonEmpty(IReadOnlyDictionary<string, string?> args, params string[] keys)
    {
        foreach (var key in keys)
            if (args.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v))
                return v;
        return null;
    }

    private static bool IsTruthy(string? value)
        => value is not null &&
           (value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            value == "1");

    private static Task RespondAsync(HttpListenerContext ctx, int status, string body, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = contentType;
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        return ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ContinueWith(_ => ctx.Response.Close());
    }
}
