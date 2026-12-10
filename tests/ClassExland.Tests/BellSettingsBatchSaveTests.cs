using ClassExland.Features.Bell;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 设置页批量赋值 + 单次落盘（Task E5）。以前每个属性都同步写一遍磁盘，
/// 一次保存要写十几遍文件，全在 UI 线程上。
/// </summary>
public class BellSettingsBatchSaveTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-bell-batch-" + Guid.NewGuid().ToString("N"));

    private string OptionsPath => Path.Combine(_root, "bell-options.json");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private BellSettings NewSettings() => new(new PluginPaths(_root));

    [Fact]
    public void 批量作用域内不落盘_退出时写一次()
    {
        var settings = NewSettings();
        var before = File.ReadAllText(OptionsPath);

        var batch = settings.BeginBatch();
        settings.DefaultPrepSeconds = 137;
        settings.ClassEndDelaySeconds = 91;
        settings.PreNoticeLeadSeconds = 45;
        settings.EnableBell = false;

        // 作用域内一次磁盘写都没有：中途被远程同步读到也不会看到半成品配置。
        Assert.Equal(before, File.ReadAllText(OptionsPath));

        batch.Dispose();

        var after = File.ReadAllText(OptionsPath);
        Assert.NotEqual(before, after);
        Assert.Contains("137", after, StringComparison.Ordinal);
        Assert.Contains("91", after, StringComparison.Ordinal);
        Assert.Contains("45", after, StringComparison.Ordinal);
    }

    [Fact]
    public void 作用域内没有实际变化时不写文件()
    {
        var settings = NewSettings();
        var before = File.ReadAllText(OptionsPath);

        using (settings.BeginBatch())
        {
            settings.DefaultPrepSeconds = settings.DefaultPrepSeconds;
        }

        Assert.Equal(before, File.ReadAllText(OptionsPath));
    }

    [Fact]
    public void 不在作用域内仍然即时落盘()
    {
        var settings = NewSettings();
        settings.DefaultPrepSeconds = 77;
        Assert.Equal(77, NewSettings().DefaultPrepSeconds);

        // 列表型属性同样保持即时保存（批量作用域外行为不变）。
        // 注意 bell-options.json 用默认编码器写出，中文会被转义，只能按重新加载后的值断言。
        settings.NoPrepBreakNames = new[] { "午休" };
        Assert.Contains("午休", NewSettings().NoPrepBreakNames);
    }

    [Fact]
    public void 嵌套作用域只在最外层退出时落盘()
    {
        var settings = NewSettings();
        var before = File.ReadAllText(OptionsPath);

        using (var outer = settings.BeginBatch())
        {
            settings.EnableBell = false;
            using (settings.BeginBatch())
            {
                settings.ClassEndDelaySeconds = 66;
            }
            Assert.Equal(before, File.ReadAllText(OptionsPath));   // 内层退出不得提前写盘
            outer.Dispose();
        }

        Assert.Contains("66", File.ReadAllText(OptionsPath), StringComparison.Ordinal);
    }

    [Fact]
    public void 设置页保存走批量作用域且先落盘再重建时间轴()
    {
        var code = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src/ClassExland/Features/Bell/BellSettingsPage.axaml.cs"));
        var batchAt = code.IndexOf("var batch = _settings.BeginBatch();", StringComparison.Ordinal);
        var disposeAt = code.IndexOf("batch.Dispose();", StringComparison.Ordinal);
        // 设置页里 InvalidateSchedule 还有别处调用，必须从落盘位置往后找保存路径上的那一次。
        var invalidateAt = code.IndexOf("_timeline.InvalidateSchedule();", disposeAt, StringComparison.Ordinal);

        Assert.True(batchAt > 0, "保存必须走批量作用域");
        Assert.True(disposeAt > batchAt, "作用域必须在保存路径上退出");
        Assert.True(invalidateAt > disposeAt, "必须先把配置落盘，再重建时间轴");
        Assert.DoesNotContain("_settings.Save();", code, StringComparison.Ordinal);
    }

    private static string FindRepoRoot([System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourcePath)!);
        for (var i = 0; i < 6 && directory is not null; i++)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ClassExland.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("找不到仓库根目录。");
    }
}
