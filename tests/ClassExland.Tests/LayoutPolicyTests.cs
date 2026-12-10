using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Layout;
using Xunit;

namespace ClassExland.Tests;

public class LayoutPolicyTests
{
    private const string ClassId = "class:11111111-1111-1111-1111-111111111111|slot:0";
    private const string BreakId = "break:22222222-2222-2222-2222-222222222222|slot:1";
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 17, 10, 0, TimeSpan.FromHours(8));

    private static LayoutConfig Config() => new()
    {
        Targets = new Dictionary<string, LayoutTarget>(StringComparer.OrdinalIgnoreCase)
        {
            ["晚间食"] = new()
            {
                ComponentConfig = "Dinner",
                Scale = 1.2,
                Opacity = 0.8,
                Anchors = new[] { BreakId }
            },
            ["数学"] = new()
            {
                ComponentConfig = "Math",
                Anchors = new[] { ClassId }
            }
        }
    };

    [Theory]
    [InlineData(ClassId, true)]
    [InlineData(BreakId, true)]
    [InlineData("CLASS:11111111-1111-1111-1111-111111111111|slot:12", true)]
    [InlineData("class:11111111-1111-1111-1111-111111111111", false)]
    [InlineData("class:11111111-1111-1111-1111-111111111111|slot:-1", false)]
    [InlineData("class:11111111-1111-1111-1111-111111111111|slot:x", false)]
    [InlineData("other:11111111-1111-1111-1111-111111111111|slot:0", false)]
    [InlineData(null, false)]
    public void IsStableAnchor_只接受带原始槽位序号的稳定Id(string? anchor, bool expected)
        => Assert.Equal(expected, LayoutPolicy.IsStableAnchor(anchor));

    [Fact]
    public void LegacyJson_没有Targets时默认空字典且忽略已移除的顺延字段()
    {
        var config = JsonSerializer.Deserialize<LayoutConfig>(
            "{\"ClassComponentConfig\":\"Compact\",\"ClassScale\":0.8,\"PostponeStepSeconds\":30,\"MaxPostpones\":3}");

        Assert.NotNull(config);
        Assert.Empty(config.Targets);
        Assert.Equal("Compact", config.ClassComponentConfig);
        Assert.Equal("offclass", config.BreakComponentConfig);
        Assert.Equal(60, config.PrepareLayoutSwitchLeadSeconds);
        Assert.Null(typeof(LayoutConfig).GetProperty("PostponeStepSeconds"));
        Assert.Null(typeof(LayoutConfig).GetProperty("MaxPostpones"));
        var json = JsonSerializer.Serialize(config);
        Assert.DoesNotContain("PostponeStepSeconds", json);
        Assert.DoesNotContain("MaxPostpones", json);
    }

    [Fact]
    public void Sanitize_清理空名称保留锚点重复项并校验数值()
    {
        var config = new LayoutConfig
        {
            ClassScale = double.NaN,
            ClassOpacity = double.PositiveInfinity,
            Targets = new Dictionary<string, LayoutTarget>
            {
                [" "] = new(),
                ["class"] = new() { ComponentConfig = "IllegalReserved" },
                [" 晚间食 "] = new()
                {
                    ComponentConfig = " Dinner ",
                    Scale = 99,
                    Opacity = -1,
                    Anchors = new[] { $" {BreakId.ToUpperInvariant()} ", BreakId, "", "17:05", "break:not-a-guid" }
                }
            }
        };

        LayoutConfig.Sanitize(config);

        Assert.Equal(0.75, config.ClassScale);
        Assert.Equal(0.5, config.ClassOpacity);
        Assert.Single(config.Targets);
        var target = config.Targets["晚间食"];
        Assert.Equal("Dinner", target.ComponentConfig);
        Assert.Equal(1.0, target.Scale);
        Assert.Equal(1.0, target.Opacity);
        Assert.Equal(BreakId.ToUpperInvariant(), Assert.Single(target.Anchors));
    }

    [Fact]
    public void Sanitize_重复锚点只保留一个且不修改输入列表()
    {
        var target = new LayoutTarget { Anchors = new[] { BreakId, BreakId, ClassId } };
        var config = new LayoutConfig { Targets = new() { ["x"] = target } };

        LayoutConfig.Sanitize(config);

        Assert.Equal(2, config.Targets["x"].Anchors.Count);
        Assert.Equal(3, target.Anchors.Count);
    }

    [Theory]
    [InlineData(ClassId, "数学")]
    [InlineData("CLASS:11111111-1111-1111-1111-111111111111|SLOT:0", "数学")]
    [InlineData(BreakId, "晚间食")]
    [InlineData("class:33333333-3333-3333-3333-333333333333|slot:2", null)]
    [InlineData(null, null)]
    public void MatchAnchor_按稳定Id匹配且不依赖时间或科目文本(string? stableId, string? expected)
        => Assert.Equal(expected, LayoutPolicy.MatchAnchor(Config(), stableId));

    [Theory]
    [InlineData(VirtualTimeState.OnClass, ClassId, "数学")]
    [InlineData(VirtualTimeState.PrepareOnClass, ClassId, "数学")]
    [InlineData(VirtualTimeState.Breaking, BreakId, "晚间食")]
    [InlineData(VirtualTimeState.AfterSchool, BreakId, "晚间食")]
    [InlineData(VirtualTimeState.OnClass, null, "class")]
    [InlineData(VirtualTimeState.PrepareOnClass, null, "class")]
    [InlineData(VirtualTimeState.Breaking, null, "break")]
    [InlineData(VirtualTimeState.AfterSchool, null, "break")]
    [InlineData(VirtualTimeState.None, null, null)]
    public void 自动优先级_命名锚点高于class和break兜底(VirtualTimeState state, string? stableId, string? expected)
        => Assert.Equal(expected, LayoutPolicy.ResolveAutomaticTarget(Config(), state, stableId, Monday));

    [Fact]
    public void 预备铃提前窗口_使用下一节命名锚点且不依赖当前课间锚点()
    {
        var config = Config();
        var prepareAt = new DateTimeOffset(2026, 11, 30, 8, 58, 0, TimeSpan.FromHours(8));
        var nextPrepare = new BellMoment(prepareAt, BellMomentKind.PrepareBell, "B", null, 120)
        {
            StableId = ClassId
        };

        Assert.Equal("晚间食", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.Breaking,
            BreakId, prepareAt.AddSeconds(-61), nextPrepare));
        Assert.Equal("数学", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.Breaking,
            BreakId, prepareAt.AddSeconds(-30), nextPrepare));
        Assert.Equal("数学", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.PrepareOnClass,
            ClassId, prepareAt, nextPrepare));
        Assert.Null(LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.None,
            null, prepareAt.AddSeconds(30), nextPrepare));
    }

    [Fact]
    public void 预备铃提前窗口_时间规则仍优先且零提前量关闭窗口()
    {
        var config = Config();
        var prepareAt = new DateTimeOffset(2026, 11, 30, 8, 58, 0, TimeSpan.FromHours(8));
        var nextPrepare = new BellMoment(prepareAt, BellMomentKind.PrepareBell, "B", null, 120)
        {
            StableId = ClassId
        };
        config.TimeRules.Add(new LayoutTimeRule
        {
            Name = "覆盖",
            Target = "break",
            StartTime = new TimeOnly(8, 57),
            EndTime = new TimeOnly(8, 59),
            DaysOfWeek = new[] { DayOfWeek.Monday }
        });

        Assert.Equal("break", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.Breaking,
            BreakId, prepareAt, nextPrepare));
        config.TimeRules.Clear();
        config.PrepareLayoutSwitchLeadSeconds = 0;
        Assert.Equal("晚间食", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.Breaking,
            BreakId, prepareAt, nextPrepare));
    }

    [Fact]
    public void Sanitize_提前切换秒数越界回退默认60秒()
    {
        var tooLarge = new LayoutConfig { PrepareLayoutSwitchLeadSeconds = 601 };
        var negative = new LayoutConfig { PrepareLayoutSwitchLeadSeconds = -1 };
        var disabled = new LayoutConfig { PrepareLayoutSwitchLeadSeconds = 0 };

        LayoutConfig.Sanitize(tooLarge);
        LayoutConfig.Sanitize(negative);
        LayoutConfig.Sanitize(disabled);

        Assert.Equal(60, tooLarge.PrepareLayoutSwitchLeadSeconds);
        Assert.Equal(60, negative.PrepareLayoutSwitchLeadSeconds);
        Assert.Equal(0, disabled.PrepareLayoutSwitchLeadSeconds);
        Assert.Equal(0.75, new LayoutConfig().ClassScale);
    }

    [Fact]
    public void 离开锚点_恢复当前状态兜底()
    {
        var config = Config();
        Assert.Equal("数学", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.OnClass, ClassId, Monday));
        Assert.Equal("class", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.OnClass, "class:other", Monday));
        Assert.Equal("晚间食", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.Breaking, BreakId, Monday));
        Assert.Equal("break", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.AfterSchool, "break:other", Monday));
    }

    [Fact]
    public void 手动目标_内置与命名均合法且内置不区分大小写()
    {
        var config = Config();
        Assert.Equal("class", LayoutPolicy.ResolveCommandTarget(" CLASS ", config).Target);
        Assert.Equal("break", LayoutPolicy.ResolveCommandTarget("Break", config).Target);
        var named = LayoutPolicy.ResolveCommandTarget(" 晚间食 ", config);
        Assert.True(named.Ok);
        Assert.Equal("晚间食", named.Target);
        Assert.False(LayoutPolicy.ResolveCommandTarget("unknown", config).Ok);
        Assert.False(LayoutPolicy.ResolveCommandTarget("", config).Ok);
    }

    [Fact]
    public void 推荐自动化说明_说明ClassEnd立即应用且不再描述顺延()
    {
        var description = RecommendedAutomation.Description(new LayoutConfig());

        Assert.Contains("ClassEnd", description);
        Assert.Contains("立即", description);
        Assert.DoesNotContain("拖堂", description);
        Assert.DoesNotContain("顺延", description);
    }

    [Fact]
    public void 推荐自动化片段_保留宿主下课触发器延迟()
    {
        using var document = JsonDocument.Parse(RecommendedAutomation.Generate(new LayoutConfig
        {
            ClassEndDelaySeconds = 42
        }));
        var workflow = document.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("ActionSet").GetProperty("Name").GetString()?.Contains("下课") == true);
        var settings = workflow.GetProperty("Triggers")[0].GetProperty("Settings");

        Assert.Equal(3, settings.GetProperty("TargetState").GetInt32());
        Assert.Equal(-42, settings.GetProperty("TimeSeconds").GetInt32());
    }

    [Fact]
    public void 时间规则_按星期和边界匹配且优先于锚点()
    {
        var config = Config();
        config.TimeRules.Add(new LayoutTimeRule
        {
            Name = "测试",
            Target = "break",
            StartTime = new TimeOnly(17, 5),
            EndTime = new TimeOnly(17, 45),
            DaysOfWeek = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
        });

        Assert.Equal("break", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.OnClass, ClassId,
            new DateTimeOffset(2026, 11, 30, 17, 5, 0, TimeSpan.FromHours(8))));
        Assert.Equal("break", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.OnClass, ClassId,
            new DateTimeOffset(2026, 11, 30, 17, 44, 59, TimeSpan.FromHours(8))));
        Assert.Equal("数学", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.OnClass, ClassId,
            new DateTimeOffset(2026, 11, 30, 17, 45, 0, TimeSpan.FromHours(8))));
        Assert.Equal("数学", LayoutPolicy.ResolveAutomaticTarget(config, VirtualTimeState.OnClass, ClassId,
            new DateTimeOffset(2026, 12, 6, 17, 10, 0, TimeSpan.FromHours(8))));
    }

    [Fact]
    public void Sanitize_时间规则清理无效目标星期和倒置区间()
    {
        var config = new LayoutConfig
        {
            Targets = new() { ["数学"] = new() },
            TimeRules = new()
            {
                new() { Target = "unknown", StartTime = new(17, 0), EndTime = new(18, 0), DaysOfWeek = new[] { DayOfWeek.Monday } },
                new() { Target = "数学", StartTime = new(18, 0), EndTime = new(17, 0), DaysOfWeek = new[] { DayOfWeek.Monday } },
                new() { Target = "数学", StartTime = new(17, 0), EndTime = new(18, 0), DaysOfWeek = Array.Empty<DayOfWeek>() },
                new() { Target = "数学", StartTime = new(17, 0), EndTime = new(18, 0), DaysOfWeek = new[] { DayOfWeek.Monday, DayOfWeek.Monday } }
            }
        };

        LayoutConfig.Sanitize(config);

        var rule = Assert.Single(config.TimeRules);
        Assert.Equal("数学", rule.Target);
        Assert.Equal(DayOfWeek.Monday, Assert.Single(rule.DaysOfWeek));
    }

    [Fact]
    public void JsonRoundTrip_命名配置与锚点可持久化()
    {
        var config = Config();
        config.TimeRules.Add(new LayoutTimeRule
        {
            Name = "晚间食",
            Target = "晚间食",
            StartTime = new TimeOnly(17, 5),
            EndTime = new TimeOnly(17, 45),
            DaysOfWeek = new[] { DayOfWeek.Monday, DayOfWeek.Friday }
        });
        var json = JsonSerializer.Serialize(LayoutConfig.Sanitize(config));
        var loaded = JsonSerializer.Deserialize<LayoutConfig>(json);

        Assert.NotNull(loaded);
        Assert.Equal("Dinner", loaded.Targets["晚间食"].ComponentConfig);
        Assert.Equal(BreakId, Assert.Single(loaded.Targets["晚间食"].Anchors));
        Assert.Equal("数学", LayoutPolicy.MatchAnchor(loaded, ClassId));
        var rule = Assert.Single(loaded.TimeRules);
        Assert.Equal(new TimeOnly(17, 5), rule.StartTime);
        Assert.Equal(new TimeOnly(17, 45), rule.EndTime);
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Friday }, rule.DaysOfWeek);
    }

    [Theory]
    [InlineData(2026, 11, 30, 17, 9, false)]
    [InlineData(2026, 11, 30, 17, 10, true)]
    [InlineData(2026, 11, 30, 17, 44, true)]
    [InlineData(2026, 11, 30, 17, 45, false)]
    [InlineData(2026, 12, 5, 17, 20, false)]
    public void DinnerSchedule_17点10分到17点45分半开区间且周末不含(
        int year, int month, int day, int hour, int minute, bool expected)
        => Assert.Equal(expected, DinnerSchedule.Contains(
            new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Local)));

    [Fact]
    public void JsonRoundTrip_VerifyHostState默认true且可显式关闭()
    {
        Assert.True(new LayoutConfig().VerifyHostState);

        var legacy = JsonSerializer.Deserialize<LayoutConfig>("{\"Enabled\":true}");
        Assert.NotNull(legacy);
        Assert.True(legacy.VerifyHostState);

        var json = JsonSerializer.Serialize(new LayoutConfig { VerifyHostState = false });
        var loaded = JsonSerializer.Deserialize<LayoutConfig>(json);
        Assert.NotNull(loaded);
        Assert.False(loaded.VerifyHostState);
    }
}
