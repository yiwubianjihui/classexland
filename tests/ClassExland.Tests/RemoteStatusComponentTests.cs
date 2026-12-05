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
    [InlineData(SyncState.UpdateAvailable, "↻", "同步中")]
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
