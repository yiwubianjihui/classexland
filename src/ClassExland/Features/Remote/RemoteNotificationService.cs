using System.Diagnostics;
using System.Text;
using ClassExland.Contracts;

namespace ClassExland.Features.Remote;

/// <summary>
/// Windows Toast 通知服务。只接受同步编排层报告的「配置版本真实变化」事件。
/// 冷却持久化在 remote-state.json；loopback 令牌仅存在于点击链接中，不落盘。
/// </summary>
public sealed class RemoteNotificationService
{
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromMinutes(10);
    private readonly RemoteStateStore _state;
    private readonly RemoteConfigStore _configStore;
    private readonly RemoteAuditLogger _audit;
    private readonly Func<string> _dashboardUrlProvider;
    private readonly Action<string> _toastSender;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();

    public RemoteNotificationService(
        RemoteStateStore state,
        RemoteConfigStore configStore,
        IPluginPaths paths,
        RemoteAuditLogger audit,
        Func<string> dashboardUrlProvider,
        Action<string>? toastSender = null,
        TimeProvider? timeProvider = null)
    {
        _state = state;
        _configStore = configStore;
        _audit = audit;
        _dashboardUrlProvider = () => configStore.Load().Loopback.Enabled ? dashboardUrlProvider() : "";
        _toastSender = toastSender ?? SendToast;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// 真正成功且版本变化时通知。重复版本、失败、空版本、冷却期内或看板地址无效均不通知。
    /// 返回是否实际弹出 Toast（持久化冷却失败时也不会误报成功）。
    /// </summary>
    public bool NotifyConfigurationApplied(bool syncSucceeded, bool configurationChanged, string? version)
    {
        if (!syncSucceeded || !configurationChanged || string.IsNullOrWhiteSpace(version)) return false;
        if (!OperatingSystem.IsWindows()) return false;

        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var last = _state.LoadLastNotificationAt();
            if (last is not null && now - last.Value.UtcDateTime < DefaultCooldown) return false;

            string url;
            try { url = _dashboardUrlProvider(); }
            catch (Exception ex)
            {
                _audit.Log("notify-skip", "看板地址不可用：" + RemotePublicData.Redact(ex.Message), ok: false);
                return false;
            }
            if (!TryGetSafeDashboardUrl(url, out var dashboardUrl)) return false;

            var title = "班级配置已更新";
            var body = $"远程配置版本 {version} 已成功应用。点击查看本机看板。";
            if (!_state.TryMarkNotificationShown(version, now))
            {
                _audit.Log("notify-skip", "通知冷却状态写入失败，本次不重复通知", ok: false);
                return false;
            }

            try
            {
                _toastSender(BuildToastScript(title, body, dashboardUrl));
                _audit.Log("notify", $"configuration-version={version}", ok: true);
                return true;
            }
            catch (Exception ex)
            {
                _audit.Log("notify-fail", RemotePublicData.Redact(ex.Message), ok: false);
                return false;
            }
        }
    }

    public static bool TryGetSafeDashboardUrl(string? raw, out string safeUrl)
    {
        safeUrl = "";
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp || uri.Host != "127.0.0.1"
            || uri.IsDefaultPort || uri.Port is < 1024 or > 65535) return false;
        // 只允许 loopback 根路径与访问令牌，避免把远端地址或本地文件链接塞进点击动作。
        if (!string.IsNullOrEmpty(uri.AbsolutePath.Trim('/'))) return false;
        var query = uri.Query.TrimStart('?');
        var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 1 || !parts[0].StartsWith("token=", StringComparison.Ordinal)) return false;
        if (string.IsNullOrWhiteSpace(Uri.UnescapeDataString(parts[0][6..]))) return false;
        safeUrl = uri.AbsoluteUri;
        return true;
    }

    public static string BuildToastScript(string title, string body, string dashboardUrl)
    {
        if (!TryGetSafeDashboardUrl(dashboardUrl, out _)) throw new ArgumentException("看板地址不是安全的 loopback URL。", nameof(dashboardUrl));
        var encodedTitle = Convert.ToBase64String(Encoding.Unicode.GetBytes(title));
        var encodedBody = Convert.ToBase64String(Encoding.Unicode.GetBytes(body));
        var encodedUrl = Convert.ToBase64String(Encoding.Unicode.GetBytes(dashboardUrl));
        return "$ErrorActionPreference='Stop';"
            + "$t=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastGeneric);"
            + "$n=$t.GetElementsByTagName('toast');"
            + "$action=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" + encodedUrl + "'));"
            + "$n.Item(0).SetAttribute('activationType','protocol');$n.Item(0).SetAttribute('launch',$action);"
            + "$title=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" + encodedTitle + "'));"
            + "$message=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" + encodedBody + "'));"
            + "$n.Item(0).AppendChild($t.CreateTextNode($title))>$null;"
            + "$n.Item(0).AppendChild($t.CreateTextNode($message))>$null;"
            + "$toast=[Windows.UI.Notifications.ToastNotification,Windows.UI.Notifications,ContentType=WindowsRuntime]::new($t);"
            + "$notifier=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]::CreateToastNotifier('ClassExland');"
            + "$notifier.Show($toast);";
    }

    private void SendToast(string script)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-NoLogo");
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 Toast 通知进程。");
        // 最多等待 8 秒；失败由调用方记录，不阻塞配置同步。
        if (!process.WaitForExit(8000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Toast 通知进程超时。");
        }
        if (process.ExitCode != 0)
        {
            var error = process.StandardError.ReadToEnd();
            throw new InvalidOperationException(RemotePublicData.Redact(error));
        }
    }
}
