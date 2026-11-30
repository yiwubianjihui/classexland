using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ClassExland.Contracts;

namespace ClassExland.Features.Remote;

/// <summary>服务端版本历史 / diff / rollback 的客户端 API，所有请求复用 Bearer 与 HMAC 校验。</summary>
public sealed partial class RemoteSyncModule
{
    public async Task<RemoteVersionPage> GetVersionsAsync(int offset = 0, int limit = 20,
        CancellationToken ct = default)
    {
        offset = Math.Clamp(offset, 0, int.MaxValue);
        limit = Math.Clamp(limit, 1, 100);
        var result = new RemoteVersionPage { Offset = offset, Limit = limit };
        var cfg = _configStore.Load();
        if (!IsOperational(cfg)) return VersionFailure<RemoteVersionPage>(result, "远程同步已停用");
        var response = await SendVersionRequestAsync(cfg, "history",
            new Dictionary<string, string?> { ["offset"] = offset.ToString(), ["limit"] = limit.ToString() }, ct)
            .ConfigureAwait(false);
        if (!response.Ok) return VersionFailure(result, response.Message);

        try
        {
            var parsed = JsonSerializer.Deserialize<RemoteVersionPage>(response.Body, RemoteJson.Options) ?? new RemoteVersionPage();
            parsed.Ok = true;
            parsed.Message = "";
            parsed.Offset = offset;
            parsed.Limit = limit;
            return parsed;
        }
        catch (JsonException ex)
        {
            return VersionFailure(result, "历史响应格式无效：" + ex.Message);
        }
    }

    public async Task<RemoteVersionDiff> GetVersionDiffAsync(string fromVersion, string toVersion,
        CancellationToken ct = default)
    {
        var result = new RemoteVersionDiff { FromVersion = fromVersion ?? "", ToVersion = toVersion ?? "" };
        var cfg = _configStore.Load();
        if (!IsOperational(cfg)) return VersionFailure<RemoteVersionDiff>(result, "远程同步已停用");
        if (!IsCommitId(fromVersion) || !IsCommitId(toVersion))
            return VersionFailure(result, "版本 ID 必须是 64 位 SHA-256 提交 ID");
        if (string.Equals(fromVersion, toVersion, StringComparison.OrdinalIgnoreCase))
            return VersionFailure(result, "请选择两个不同的版本");

        var response = await SendVersionRequestAsync(cfg, "diff",
            new Dictionary<string, string?> { ["from"] = fromVersion, ["to"] = toVersion }, ct)
            .ConfigureAwait(false);
        if (!response.Ok) return VersionFailure(result, response.Message);
        try
        {
            var parsed = JsonSerializer.Deserialize<RemoteVersionDiff>(response.Body, RemoteJson.Options) ?? new RemoteVersionDiff();
            parsed.Ok = true;
            parsed.Message = "";
            return parsed;
        }
        catch (JsonException ex)
        {
            return VersionFailure(result, "差异响应格式无效：" + ex.Message);
        }
    }

    public async Task<RemoteRollbackResult> RollbackVersionAsync(RemoteRollbackRequest request,
        CancellationToken ct = default)
    {
        var result = new RemoteRollbackResult();
        var cfg = _configStore.Load();
        if (!IsOperational(cfg)) return VersionFailure(result, "远程同步已停用");
        request ??= new RemoteRollbackRequest();
        if (!request.Confirm) return VersionFailure(result, "回滚需要显式确认（confirm=true）");
        if (!string.Equals(request.Device, cfg.DeviceName, StringComparison.Ordinal))
            return VersionFailure(result, "回滚设备与当前设备不一致");
        if (!IsCommitId(request.TargetVersion) || !IsCommitId(request.ExpectedHead))
            return VersionFailure(result, "目标版本与 ExpectedHead 必须是 64 位 SHA-256 提交 ID");
        if (string.Equals(request.TargetVersion, request.ExpectedHead, StringComparison.OrdinalIgnoreCase))
            return VersionFailure(result, "目标版本已是当前版本，无需回滚");

        var body = JsonSerializer.Serialize(new
        {
            device = request.Device,
            target = request.TargetVersion,
            expectedHead = request.ExpectedHead,
            confirm = true
        }, RemoteJson.Options);
        var response = await SendVersionRequestAsync(cfg, "rollback", null, ct, HttpMethod.Post, body)
            .ConfigureAwait(false);
        if (!response.Ok) return VersionFailure(result, response.Message);
        try
        {
            var parsed = JsonSerializer.Deserialize<RemoteRollbackResult>(response.Body, RemoteJson.Options) ?? new RemoteRollbackResult();
            parsed.Ok = true;
            parsed.Message = string.IsNullOrWhiteSpace(parsed.Message) ? "回滚已提交" : parsed.Message;
            _state.SavePolled(parsed.Version ?? "", "", parsed.Head ?? "");
            return parsed;
        }
        catch (JsonException ex)
        {
            return VersionFailure(result, "回滚响应格式无效：" + ex.Message);
        }
    }

    private async Task<(bool Ok, string Body, string Message)> SendVersionRequestAsync(
        RemoteConfig cfg, string resource, IReadOnlyDictionary<string, string?>? query,
        CancellationToken ct, HttpMethod? method = null, string? body = null)
    {
        try
        {
            using var http = new RemoteHttpClient(cfg);
            using var resp = await http.SendAsync(serverUrl =>
            {
                var url = RemoteEndpoints.BuildVersionApiUrl(cfg, serverUrl, resource, query);
                var req = new HttpRequestMessage(method ?? HttpMethod.Get, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.BearerToken);
                var clientVersion = typeof(RemoteSyncModule).Assembly.GetName().Version?.ToString();
                if (!string.IsNullOrEmpty(clientVersion)) req.Headers.TryAddWithoutValidation("X-ClassExland-Version", clientVersion);
                if (body is not null)
                {
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    if (!string.IsNullOrEmpty(cfg.HmacSecret))
                        req.Headers.TryAddWithoutValidation("X-ClassExland-Signature", ComputeHmac(body, cfg.HmacSecret));
                }
                return req;
            }, ct, allowFailover: method != HttpMethod.Post).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, "", await DescribeVersionHttpFailureAsync(resp, raw, cfg, ct).ConfigureAwait(false));

            string? signature = resp.Headers.TryGetValues("X-ClassExland-Signature", out var values)
                ? values.FirstOrDefault() : null;
            if (!string.IsNullOrEmpty(cfg.HmacSecret)
                && !VerifySignature(raw, signature, "", cfg.HmacSecret))
                return (false, "", "版本 API 响应 HMAC 签名校验失败");
            using var document = JsonDocument.Parse(raw);
            raw = RemotePublicData.SanitizeObject(document.RootElement, cfg).GetRawText();
            return (true, raw, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return (false, "", "版本 API 请求失败：" + RemotePublicData.Redact(ex.Message, cfg));
        }
    }

    private static async Task<string> DescribeVersionHttpFailureAsync(HttpResponseMessage resp, string raw,
        RemoteConfig cfg, CancellationToken ct)
    {
        string? detail = null;
        string? code = null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("message", out var message)) detail = message.GetString();
                if (doc.RootElement.TryGetProperty("error", out var error)) code = error.GetString();
            }
        }
        catch { /* 非 JSON 错误不回显原文 */ }
        return $"版本 API：HTTP {(int)resp.StatusCode}"
            + (string.IsNullOrWhiteSpace(code) ? "" : $"（{code}）")
            + (string.IsNullOrWhiteSpace(detail) ? "" : "：" + RemotePublicData.Redact(detail, cfg));
    }

    private static bool IsCommitId(string? value)
        => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static T VersionFailure<T>(T result, string message) where T : class, new()
    {
        var ok = typeof(T).GetProperty("Ok");
        var text = typeof(T).GetProperty("Message");
        ok?.SetValue(result, false);
        text?.SetValue(result, RemotePublicData.Redact(message));
        return result;
    }
}
