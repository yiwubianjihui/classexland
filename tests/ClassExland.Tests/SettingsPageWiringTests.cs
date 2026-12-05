using System.Runtime.CompilerServices;
using ClassExland.Features.Lucky;
using Xunit;

namespace ClassExland.Tests;

/// <summary>设置入口与标签结构回归：SDK 没有插件自定义分组，只能保留一个扩展设置页。</summary>
public sealed class SettingsPageWiringTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Fact]
    public void 五个模块各自注册一个设置入口()
    {
        var plugin = File.ReadAllText(Path.Combine(RepoRoot, "src", "ClassExland", "Plugin.cs"));

        Assert.Equal(6, Count(plugin, "AddSettingsPage<"));
        foreach (var page in new[] { "BellSettingsPage", "DutySettingsPage", "LayoutSettingsPage", "LuckySettingsPage", "RemoteSettingsPage", "ClassFlowSettingsPage" })
            Assert.Contains($"AddSettingsPage<{page}>()", plugin);
        Assert.DoesNotContain("ClassExlandSettingsPage", plugin);
    }

    [Fact]
    public void 每个设置页都有唯一元数据且不再有聚合页()
    {
        var pages = new[]
        {
            ("src/ClassExland/Features/Bell/BellSettingsPage.axaml.cs", "yibianhui.classexland.bell"),
            ("src/ClassExland/Features/Duty/Views/SettingsPages/DutySettingsPage.axaml.cs", "yibianhui.classexland.duty"),
            ("src/ClassExland/Features/Layout/LayoutSettingsPage.axaml.cs", "yibianhui.classexland.layout"),
            ("src/ClassExland/Features/Lucky/LuckySettingsPage.axaml.cs", "yibianhui.classexland.lucky"),
            ("src/ClassExland/Features/Remote/RemoteSettingsPage.axaml.cs", "yibianhui.classexland.remote"),
            ("src/ClassExland/Features/ClassFlow/ClassFlowSettingsPage.axaml.cs", "yibianhui.classexland.flow")
        };
        var ids = new HashSet<string>();
        foreach (var (path, id) in pages)
        {
            var code = File.ReadAllText(Path.Combine(RepoRoot, path));
            Assert.Contains($"SettingsPageInfo(\"{id}\"", code);
            Assert.True(ids.Add(id), $"设置页 id 重复：{id}");
        }
        Assert.False(Directory.Exists(Path.Combine(RepoRoot, "src", "ClassExland", "Views", "SettingsPages")));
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

    [Fact]
    public void 铃声设置页仅在自定义项时显示路径控件()
    {
        var root = Path.Combine(RepoRoot, "src", "ClassExland", "Features", "Bell");
        var xaml = File.ReadAllText(Path.Combine(root, "BellSettingsPage.axaml"));
        var code = File.ReadAllText(Path.Combine(root, "BellSettingsPage.axaml.cs"));

        Assert.Contains("x:Name=\"SoundCustomPanel\"", xaml);
        Assert.Contains("x:Name=\"PreNoticeCustomPanel\"", xaml);
        Assert.Contains("SelectionChanged=\"SoundBuiltInCombo_OnSelectionChanged\"", xaml);
        Assert.Contains("SelectionChanged=\"PreNoticeBuiltInCombo_OnSelectionChanged\"", xaml);
        Assert.Contains("SoundCustomPanel.IsVisible", code);
        Assert.Contains("PreNoticeCustomPanel.IsVisible", code);
        Assert.Contains("BuiltInBellSounds.TryParse", code);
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
