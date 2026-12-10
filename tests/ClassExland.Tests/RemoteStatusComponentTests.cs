using System.Runtime.CompilerServices;
using ClassExland.Features.Remote;
using Xunit;

namespace ClassExland.Tests;

/// <summary>轻量状态组件的文案映射与接线守卫。</summary>
public class RemoteStatusComponentTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Theory]
    [InlineData(SyncState.Syncing, "↻", "同步中")]
    [InlineData(SyncState.UpdateAvailable, "↑", "新版本")]
    [InlineData(SyncState.Pending, "◷", "待审")]
    [InlineData(SyncState.Failed, "!", "失败")]
    [InlineData(SyncState.Uploaded, "✓", "已同步")]
    [InlineData(SyncState.UpToDate, "✓", "已同步")]
    public void 状态映射为图标加短文字(SyncState state, string icon, string text)
    {
        var view = RemoteStatusText.Map(state);
        Assert.Equal(icon, view.Icon);
        Assert.Equal(text, view.Text);
    }

    [Fact]
    public void 有新版本不再借用同步中的文案()
    {
        // 1.0.0.44 之前 UpdateAvailable 也显示「同步中」，用户看到的就是「一直在同步」。
        Assert.NotEqual(RemoteStatusText.Map(SyncState.UpdateAvailable).Text,
            RemoteStatusText.Map(SyncState.Syncing).Text);
        Assert.True(RemoteStatusText.IsTransient(SyncState.Syncing));
        Assert.True(RemoteStatusText.IsTransient(SyncState.UpdateAvailable));
        Assert.False(RemoteStatusText.IsTransient(SyncState.Pending));
        Assert.False(RemoteStatusText.IsTransient(SyncState.Failed));
        Assert.False(RemoteStatusText.IsTransient(SyncState.UpToDate));
    }

    [Fact]
    public void 瞬时状态需连续保持驻留时长才上屏且稳定状态立即切换()
    {
        var t0 = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.FromHours(8));
        var dwell = new RemoteStatusDwell(TimeSpan.FromSeconds(12));
        var synced = RemoteStatusText.Map(SyncState.UpToDate);
        var syncing = RemoteStatusText.Map(SyncState.Syncing);

        Assert.Equal(synced, dwell.Accept(synced, false, t0));          // 首次立即生效
        Assert.Equal(synced, dwell.Accept(syncing, true, t0));          // 刚出现，先不切
        Assert.Equal(synced, dwell.Accept(syncing, true, t0.AddSeconds(5)));
        Assert.Equal(synced, dwell.Accept(syncing, true, t0.AddSeconds(11)));
        Assert.Equal(syncing, dwell.Accept(syncing, true, t0.AddSeconds(12))); // 连续满 12 秒才切
        Assert.Equal(syncing, dwell.Accept(syncing, true, t0.AddSeconds(20)));

        // 一闪而过的抖动（下一轮就回到已同步）永不改变显示。
        var blip = new RemoteStatusDwell(TimeSpan.FromSeconds(12));
        blip.Accept(synced, false, t0);
        Assert.Equal(synced, blip.Accept(syncing, true, t0));
        Assert.Equal(synced, blip.Accept(synced, false, t0.AddSeconds(5)));
        Assert.Equal(synced, blip.Accept(syncing, true, t0.AddSeconds(10)));
        Assert.Equal(synced, blip.Accept(synced, false, t0.AddSeconds(15)));

        // 真实故障不被驻留延迟。
        Assert.Equal(RemoteStatusText.Map(SyncState.Failed),
            dwell.Accept(RemoteStatusText.Map(SyncState.Failed), false, t0.AddSeconds(21)));
    }

    [Fact]
    public void 待审状态使用独立枚举值且不改变既有状态序号()
    {
        Assert.Equal(7, (int)SyncState.Pending);
        Assert.Equal(0, (int)SyncState.Disabled);
        Assert.Equal(6, (int)SyncState.Uploaded);
    }

    [Fact]
    public void 组件已注册且UI只有图标与短文字()
    {
        var registration = File.ReadAllText(Path.Combine(RepoRoot,
            "src", "ClassExland", "Features", "Layout", "LayoutRegistration.cs"));
        Assert.Contains("AddComponent<RemoteStatusComponent, RemoteStatusComponentSettings>()", registration);

        var code = File.ReadAllText(Path.Combine(RepoRoot,
            "src", "ClassExland", "Features", "Layout", "Controls", "RemoteStatusComponent.cs"));
        var xaml = File.ReadAllText(Path.Combine(RepoRoot,
            "src", "ClassExland", "Features", "Layout", "Controls", "RemoteStatusComponent.axaml"));
        Assert.Contains("IconText", xaml);
        Assert.Contains("StateText", xaml);
        Assert.Contains("RemoteStatusText.Map", code);
        Assert.Contains("PostMainTimerTicked", code);
        Assert.Contains("Dispatcher.UIThread.Post", code);
        // 文本驻留：瞬时状态不再一闪一闪。
        Assert.Contains("RemoteStatusDwell", code);
        Assert.Contains("IsTransient", code);
        // 订阅与退订成对，且都挂在 attach/detach 上（构造期订阅会随布局切换泄漏实例）。
        var attach = code[(code.IndexOf("OnAttachedToVisualTree", StringComparison.Ordinal)..)];
        var detach = code[(code.IndexOf("OnDetachedFromVisualTree", StringComparison.Ordinal)..)];
        Assert.Contains("HookEvents()", attach.Split("OnPostMainTimerTicked")[0]);
        Assert.Contains("UnhookEvents()", detach);
        Assert.Contains("PostMainTimerTicked -= OnPostMainTimerTicked", code);
        Assert.Contains("PropertyChanged -= OnSettingsPropertyChanged", code);
        // 组件只读，绝不自己发通知或写配置。
        Assert.DoesNotContain("NotifySyncCompleted", code);
        Assert.DoesNotContain("Toast", code, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 设置项把刷新间隔夹在5到10秒()
    {
        var settings = new ClassExland.Features.Layout.Controls.RemoteStatusComponentSettings();
        Assert.Equal(5, settings.RefreshSeconds);

        settings.RefreshSeconds = 999;
        Assert.Equal(10, settings.RefreshSeconds);
        settings.RefreshSeconds = 0;
        Assert.Equal(5, settings.RefreshSeconds);
    }

    private static string FindRepoRoot([CallerFilePath] string sourcePath = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourcePath)!);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ClassExland.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("无法定位 ClassExland 解决方案根目录。");
    }
}
