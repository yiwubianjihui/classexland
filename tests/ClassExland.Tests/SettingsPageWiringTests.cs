using System.Runtime.CompilerServices;
using ClassExland.Features.Lucky;
using Xunit;

namespace ClassExland.Tests;

/// <summary>设置入口与标签结构回归：SDK 没有插件自定义分组，只能保留一个扩展设置页。</summary>
public sealed class SettingsPageWiringTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Fact]
    public void 只注册一个ClassExland统一设置入口()
    {
        var plugin = File.ReadAllText(Path.Combine(RepoRoot, "src", "ClassExland", "Plugin.cs"));

        Assert.Equal(1, Count(plugin, "AddSettingsPage<"));
        Assert.Contains("AddSettingsPage<ClassExlandSettingsPage>()", plugin);
    }

    [Fact]
    public void 统一页面包含五个模块标签()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot, "src", "ClassExland", "Views", "SettingsPages", "ClassExlandSettingsPage.axaml"));

        foreach (var header in new[] { "预备铃", "值日", "界面切换", "幸运摇人", "远程同步" })
            Assert.Contains($"Header=\"{header}\"", xaml);
    }

    [Fact]
    public void 子页面不再单独注册导航入口()
    {
        var registrations = new[]
        {
            "src/ClassExland/Features/Bell/BellRegistration.cs",
            "src/ClassExland/Features/Duty/DutyRegistration.cs",
            "src/ClassExland/Features/Layout/LayoutRegistration.cs",
            "src/ClassExland/Features/Lucky/LuckyRegistration.cs",
            "src/ClassExland/Features/Remote/RemoteRegistration.cs"
        };

        foreach (var relativePath in registrations)
            Assert.DoesNotContain("AddSettingsPage<", File.ReadAllText(Path.Combine(RepoRoot, relativePath)));
    }

    [Fact]
    public void Lucky设置页覆盖配置模型全部实例字段()
    {
        var code = File.ReadAllText(Path.Combine(RepoRoot, "src", "ClassExland", "Features", "Lucky", "LuckySettingsPage.axaml.cs"));

        foreach (var property in typeof(LuckyConfig).GetProperties())
            Assert.Contains(property.Name, code);
    }

    [Fact]
    public void Remote设置页不提供地址令牌编辑或展示()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot, "src", "ClassExland", "Features", "Remote", "RemoteSettingsPage.axaml"));

        Assert.Contains("打开 remote.json", xaml);
        Assert.Contains("版本管理", xaml);
        Assert.Contains("PluginCurrentVersionText", xaml);
        Assert.Contains("PluginRemoteVersionText", xaml);
        Assert.Contains("PluginStageText", xaml);
        Assert.Contains("PluginErrorText", xaml);
        Assert.Contains("检查插件更新", xaml);
        Assert.Contains("下载更新（暂存）", xaml);
        Assert.Contains("应用并重启", xaml);
        Assert.DoesNotContain("ServerUrl", xaml);
        Assert.DoesNotContain("BearerToken", xaml);
        Assert.DoesNotContain("HmacSecret", xaml);
    }

    [Fact]
    public void Remote设置页插件更新入口复用命令安全链()
    {
        var code = File.ReadAllText(Path.Combine(RepoRoot, "src", "ClassExland", "Features", "Remote", "RemoteSettingsPage.axaml.cs"));

        Assert.Contains("CommandNames.Plugin.Status", code);
        Assert.Contains("CommandNames.Plugin.Check", code);
        Assert.Contains("CommandNames.Plugin.Update", code);
        Assert.Contains("[\"confirm\"] = \"yes\"", code);
        Assert.Contains("\"settings\", true, false", code);
        Assert.Contains("SettingsConfirmation.ConfirmAsync", code);
        Assert.Contains("PluginStageText.Text", code);
        Assert.Contains("PluginErrorText.Text", code);
    }

    [Fact]
    public void Remote通知服务已接线()
    {
        var registration = File.ReadAllText(Path.Combine(RepoRoot, "src", "ClassExland", "Features", "Remote", "RemoteRegistration.cs"));

        Assert.Contains("new RemoteNotificationService", registration);
    }

    [Fact]
    public void Lucky文档只使用实际配置字段()
    {
        var doc = File.ReadAllText(Path.Combine(RepoRoot, "docs", "LUCKY-PICKER.md"));

        Assert.Contains("OverlayTemplate", doc);
        Assert.Contains("EnableMask", doc);
        Assert.DoesNotContain("MessageTemplate", doc);
        Assert.DoesNotContain("MaskTitle", doc);
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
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
