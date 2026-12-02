using ClassExland.Contracts;
using ClassExland.Features.Bell;
using ClassIsland.Shared.Models.Profile;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 设置页表格必须显示「按课间时长计算的实际提前量」，而不是档案里兜底的 120。
/// 2026-12-03 用户反馈：预备铃界面全是 120s，预期有些 180s。
/// </summary>
public class BellSlotCatalogTests
{
    private sealed class Paths : IPluginPaths
    {
        public Paths(string root) { Root = root; Directory.CreateDirectory(root); }
        public string Root { get; }
        public string ConfigDirectory => Root;
        public string BackupDirectory => Path.Combine(Root, "Backups");
        public string AuditLogPath => Path.Combine(Root, "audit.log");
        public string CacheDirectory => Path.Combine(Root, "Cache");
        public string Get(string relativeFileName) => Path.Combine(Root, relativeFileName);
    }

    private static BellSettings NewSettings(Paths paths)
    {
        File.WriteAllText(paths.Get("bell.json"), "[]");
        File.WriteAllText(paths.Get("bell-options.json"), """
        {
          "EnableBell": true,
          "DefaultPrepMode": "ByBreak",
          "BreakPrepRules": [
            { "breakMinutes": 10, "prepSeconds": 120 },
            { "breakMinutes": 15, "prepSeconds": 180 }
          ]
        }
        """);
        return new BellSettings(paths);
    }

    private static TimeLayoutItem Item(int type, string start, string end, string? name = null)
        => new()
        {
            TimeType = type,
            StartTime = TimeSpan.Parse(start),
            EndTime = TimeSpan.Parse(end),
            BreakName = name ?? ""
        };

    [Fact]
    public void 表格_按课间时长显示120与180_间操与无课间显示NoPrep()
    {
        var root = Path.Combine(Path.GetTempPath(), "cex-catalog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new Paths(root);
            var settings = NewSettings(paths);
            var layout = new TimeLayout { Name = "平日" };
            layout.Layouts.Add(Item(0, "08:40", "09:00"));          // 无前一课间
            layout.Layouts.Add(Item(1, "09:00", "09:10"));          // 10 分钟
            layout.Layouts.Add(Item(0, "09:10", "09:40"));          // → 120
            layout.Layouts.Add(Item(1, "09:40", "09:55"));          // 15 分钟
            layout.Layouts.Add(Item(0, "09:55", "10:30"));          // → 180
            layout.Layouts.Add(Item(1, "10:30", "10:45", "间操/课间"));
            layout.Layouts.Add(Item(0, "10:45", "11:15"));          // 间操 → NoPrep

            var profile = new Profile { Name = "测试" };
            profile.TimeLayouts[Guid.NewGuid()] = layout;

            var rows = BellSlotCatalog.Enumerate(profile, settings);
            Assert.Equal(4, rows.Count);
            Assert.Equal(BellSettings.NoPrep, rows[0].EffectivePrep);
            Assert.Equal(120, rows[1].EffectivePrep);
            Assert.Equal(180, rows[2].EffectivePrep);
            Assert.Equal(BellSettings.NoPrep, rows[3].EffectivePrep);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void 策略_固定与关闭模式不受课间影响()
    {
        var rules = BellBreakPrepRule.Defaults;
        Assert.Equal(150, BellPrepPolicy.Resolve(150, BellPrepMode.Fixed, BellPrepMode.ByBreak,
            afterBreak: true, TimeSpan.FromMinutes(10), "", rules));
        // Fixed 是显式单节覆盖：即使没有前一课间也按填写值响（与旧语义一致）。
        Assert.Equal(120, BellPrepPolicy.Resolve(120, BellPrepMode.Fixed, BellPrepMode.ByBreak,
            afterBreak: false, null, "", rules));
        Assert.Equal(BellSettings.NoPrep, BellPrepPolicy.Resolve(-1, BellPrepMode.Fixed, BellPrepMode.ByBreak,
            afterBreak: true, TimeSpan.FromMinutes(10), "", rules));
        Assert.Equal(BellSettings.NoPrep, BellPrepPolicy.Resolve(120, BellPrepMode.Off, BellPrepMode.ByBreak,
            afterBreak: true, TimeSpan.FromMinutes(10), "", rules));
    }

    [Fact]
    public void 策略_长课间与午休与间操不设预备铃()
    {
        var rules = BellBreakPrepRule.Defaults;
        Assert.Equal(BellSettings.NoPrep, BellPrepPolicy.Resolve(120, BellPrepMode.ByBreak, BellPrepMode.ByBreak,
            afterBreak: true, TimeSpan.FromMinutes(35), "晚间食", rules));
        Assert.Equal(BellSettings.NoPrep, BellPrepPolicy.Resolve(120, BellPrepMode.ByBreak, BellPrepMode.ByBreak,
            afterBreak: true, TimeSpan.FromMinutes(88), "午休", rules));
        Assert.Equal(BellSettings.NoPrep, BellPrepPolicy.Resolve(120, BellPrepMode.ByBreak, BellPrepMode.ByBreak,
            afterBreak: true, TimeSpan.FromMinutes(15), "间操/课间", rules));
        Assert.Equal(180, BellPrepPolicy.Resolve(120, BellPrepMode.ByBreak, BellPrepMode.ByBreak,
            afterBreak: true, TimeSpan.FromMinutes(20), "", rules));
    }
}
