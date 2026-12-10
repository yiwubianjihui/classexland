using System.Diagnostics;
using System.Text;
using ClassExland.Features.Remote;

namespace ClassExland.Features.Update;

/// <summary>更新成功通知。优先复用远程通知服务，看板未启用时发送无链接的独立 Toast。</summary>
public sealed class PluginUpdateNotifications : IPluginUpdateNotifications
{
    private readonly RemoteNotificationService? _remote;

    public PluginUpdateNotifications(RemoteNotificationService? remote = null) => _remote = remote;

    public Task NotifySucceededAsync(string version, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(version) || !OperatingSystem.IsWindows()) return Task.CompletedTask;
        if (_remote?.NotifyConfigurationApplied(true, true, version) == true) return Task.CompletedTask;
        try { SendToast(version); } catch { /* 通知是尽力而为，不能改变已成功的更新结果。 */ }
        return Task.CompletedTask;
    }

    private static void SendToast(string version)
    {
        var title = Escape("ClassExland 更新成功");
        var body = Escape($"插件已更新到 {version}，ClassIsland 已重新启动。");
        // ToastText02 + PowerShell 已注册的 AUMID：PS 5.1 不认识 ToastGeneric，
        // 且未注册的 'ClassExland' AUMID 会让通知静默不显示。
        var xml = $"<toast><visual><binding template='ToastText02'><text id='1'>{title}</text><text id='2'>{body}</text></binding></visual></toast>";
        var encodedXml = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));
        var script = "$ErrorActionPreference='Stop';"
            + "$x=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + encodedXml + "'));"
            + "$d=[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom,ContentType=WindowsRuntime]::new();$d.LoadXml($x);"
            + "$n=[Windows.UI.Notifications.ToastNotification,Windows.UI.Notifications,ContentType=WindowsRuntime]::new($d);"
            + "$notifier=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]::CreateToastNotifier('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe');"
            + "$notifier.Show($n);";
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("-NoLogo"); info.ArgumentList.Add("-NoProfile"); info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command"); info.ArgumentList.Add(script);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动通知。");
        if (!process.WaitForExit(8000)) throw new TimeoutException("通知超时。");
        if (process.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd());
    }

    private static string Escape(string value) => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
