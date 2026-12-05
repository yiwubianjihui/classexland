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

    /// <summary>
    /// 同步完成通知的合并窗口：上传与随后的应用经常挨着发生，60 秒内只弹第一条，
    /// 避免上课时桌面被连环 Toast 刷屏（用户 2026-12-02 决定）。
    /// </summary>
    public static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(60);
    private readonly RemoteStateStore _state;
    private readonly RemoteConfigStore _configStore;
    private readonly RemoteAuditLogger _audit;
    private readonly Func<string> _dashboardUrlProvider;
    private readonly Action<string> _toastSender;
    private readonly Func<bool> _toastAllowed;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();

    public RemoteNotificationService(
        RemoteStateStore state,
        RemoteConfigStore configStore,
        IPluginPaths paths,
        RemoteAuditLogger audit,
        Func<string> dashboardUrlProvider,
        Action<string>? toastSender = null,
        TimeProvider? timeProvider = null,
        Func<bool>? toastAllowed = null)
    {
        _state = state;
        _configStore = configStore;
        _audit = audit;
        _dashboardUrlProvider = () => configStore.Load().Loopback.Enabled ? dashboardUrlProvider() : "";
        _toastSender = toastSender ?? SendToast;
        _toastAllowed = toastAllowed ?? (() => true);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// 同步完成通知：上传待审 / 上传成功 / 应用成功 / 失败，60 秒内只弹一条（合并窗口）；
    /// 传入 <paramref name="dedupKey"/>（内容指纹）后，同一份内容即使超过合并窗口也不再重复通知。
    /// 与 <see cref="NotifyConfigurationApplied"/> 的 10 分钟冷却互不干扰，各记各的时间。
    /// </summary>
    public bool NotifySyncCompleted(string kind, string? version = null, string? detail = null, string? dedupKey = null)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (string.IsNullOrWhiteSpace(kind)) kind = "done";
        if (!_toastAllowed())
        {
            // 上课期间由课表最右侧的状态组件承载，Toast 全部关闭，只留审计。
            _audit.Log("notify-suppressed", $"sync-completed kind={kind}", ok: true);
            return false;
        }

        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var (_, lastKey, _) = _state.LoadLastSyncNotice();
            if (RemoteNoticeDedup.ShouldSkip(lastKey, dedupKey))
            {
                _audit.Log("notify-dedup", $"kind={kind}，内容 {RemoteNoticeDedup.Short(dedupKey)} 已通知过", ok: true);
                return false;
            }

            var last = _state.LoadLastSyncNoticeAt();
            if (last is not null && now - last.Value.UtcDateTime < MergeWindow)
            {
                _audit.Log("notify-merge", $"kind={kind}，{MergeWindow.TotalSeconds:0} 秒内已通知过", ok: true);
                return false;
            }

            var versionText = string.IsNullOrWhiteSpace(version) ? "" : $"（版本 {version}）";
            var (title, body) = kind switch
            {
                "upload-pending" => ("配置已上传，等待发布",
                    $"本机配置已提交云端待审{versionText}，在管理页发布后其他设备才会同步。"),
                "upload-ok" => ("配置已上传", $"本机配置已上传到云端{versionText}。"),
                "apply-ok" => ("配置已同步", $"云端配置已应用{versionText}。"),
                "merge-conflict" => ("配置合并有冲突",
                    string.IsNullOrWhiteSpace(detail) ? "有文件两边都改了，已保留本机并归档远端原文，请检查。" : TruncateForToast(detail)),
                "failed" => ("远程同步失败",
                    string.IsNullOrWhiteSpace(detail) ? "本次同步未完成，详见审计日志。" : TruncateForToast(detail)),
                _ => ("远程同步完成", string.IsNullOrWhiteSpace(detail) ? "本次同步已完成。" : TruncateForToast(detail))
            };

            if (!_state.TryMarkSyncNotice(kind, now, dedupKey))
            {
                _audit.Log("notify-skip", "同步通知状态写入失败，本次不通知", ok: false);
                return false;
            }

            try
            {
                _toastSender(BuildToastScript(title, body, null));
                _audit.Log("notify", $"sync-completed kind={kind}", ok: true);
                return true;
            }
            catch (Exception ex)
            {
                _audit.Log("notify-fail", RemotePublicData.Redact(ex.Message), ok: false);
                return false;
            }
        }
    }

    private static string TruncateForToast(string text)
    {
        var clean = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return clean.Length <= 120 ? clean : clean[..117] + "…";
    }

    /// <summary>
    /// 真正成功且版本变化时通知。重复版本、失败、空版本、冷却期内均不通知。
    /// 看板未启用或地址不安全时仍发通知，只是不带点击跳转——
    /// 否则「看板默认关闭」会让这条通知永远发不出来。
    /// </summary>
    public bool NotifyConfigurationApplied(bool syncSucceeded, bool configurationChanged, string? version)
    {
        if (!syncSucceeded || !configurationChanged || string.IsNullOrWhiteSpace(version)) return false;
        if (!OperatingSystem.IsWindows()) return false;
        if (!_toastAllowed())
        {
            _audit.Log("notify-suppressed", $"configuration-version={version}", ok: true);
            return false;
        }

        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var last = _state.LoadLastNotificationAt();
            if (last is not null && now - last.Value.UtcDateTime < DefaultCooldown) return false;

            string? dashboardUrl = null;
            try
            {
                if (TryGetSafeDashboardUrl(_dashboardUrlProvider(), out var safe)) dashboardUrl = safe;
                else _audit.Log("notify-skip-click", "看板未启用或地址不安全，通知不带跳转", ok: true);
            }
            catch (Exception ex)
            {
                _audit.Log("notify-skip-click", "看板地址不可用：" + RemotePublicData.Redact(ex.Message), ok: false);
            }

            var title = "班级配置已更新";
            var body = dashboardUrl is null
                ? $"远程配置版本 {version} 已成功应用。"
                : $"远程配置版本 {version} 已成功应用。点击查看本机看板。";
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

    public static string BuildToastScript(string title, string body, string? dashboardUrl)
    {
        // 注意：本机 PowerShell 5.1 的 WinRT 投影里没有 ToastTemplateType.ToastGeneric
        // （枚举只有 ToastImageAndText01…ToastText04），旧脚本因此每次都抛
        // 「GetTemplateContent 的参数 type 其值为空」——通知实际从未弹出。
        // 这里改为直接构造 ToastText02 XML，用 XmlDocument.LoadXml 提交，兼容 PS 5.1。
        string? safeUrl = null;
        if (dashboardUrl is not null)
        {
            if (!TryGetSafeDashboardUrl(dashboardUrl, out var safe))
                throw new ArgumentException("看板地址不是安全的 loopback URL。", nameof(dashboardUrl));
            safeUrl = safe;
        }

        var activation = safeUrl is null
            ? ""
            : $" activationType=\"protocol\" launch=\"{EscapeXml(safeUrl)}\"";
        var xml = "<toast" + activation + ">"
                  + "<visual><binding template=\"ToastText02\">"
                  + "<text id=\"1\">" + EscapeXml(title) + "</text>"
                  + "<text id=\"2\">" + EscapeXml(body) + "</text>"
                  + "</binding></visual></toast>";
        var encodedXml = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));

        // PowerShell 自己的 AppUserModelID 是系统已注册的，未注册的 'ClassExland'
        // 会让 Toast 静默不显示。
        const string psAumid =
            "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe";
        return "$ErrorActionPreference='Stop';"
            + "$xml=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + encodedXml + "'));"
            + "$doc=[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom,ContentType=WindowsRuntime]::new();"
            + "$doc.LoadXml($xml);"
            + "$toast=[Windows.UI.Notifications.ToastNotification,Windows.UI.Notifications,ContentType=WindowsRuntime]::new($doc);"
            + "$notifier=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]::CreateToastNotifier('" + psAumid + "');"
            + "$notifier.Show($toast);";
    }

    private static string EscapeXml(string value)
        => System.Security.SecurityElement.Escape(value) ?? "";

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
