using System.Text;
using ClassExland.Contracts;
using ClassExland.Features.Bell;
using ClassExland.Features.ClassFlow;
using Xunit;

namespace ClassExland.Tests;

/// <summary>连堂与晚辅导的纯逻辑测试：只改事件流，不改作息时间本身。</summary>
public class ClassFlowTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(8));

    private static BellSlot Class(int index, string start, string end, int prep = 120)
        => new($"C{index}", TimeSpan.Parse(start), TimeSpan.Parse(end), BellSlotKind.Class, prep, null,
            BellPrepMode.Fixed, $"class:{index}", index);

    private static BellSlot Break(string id, string start, string end)
        => new(id, TimeSpan.Parse(start), TimeSpan.Parse(end), BellSlotKind.Break, 0, null);

    private static TimeSpan TimeOf(DateTimeOffset at) => at.TimeOfDay;

    [Fact]
    public void 连堂_中间不放学也不响预备铃只发一条继续提示()
    {
        var slots = new[]
        {
            Break("B0", "09:30", "09:40"),
            Class(1, "09:40", "10:15", 180),
            Break("B1", "10:15", "10:30"),
            Class(2, "10:30", "11:05", 180),
            Break("B2", "11:05", "11:20"),
            Class(3, "11:20", "11:55", 180)
        };
        var options = new BellTimelineOptions
        {
            ConsecutiveResolver = index => index == 1
        };

        var moments = BellTimelineCalculator.Build(slots, options, Day);

        var continues = moments.Where(m => m.Kind == BellMomentKind.ConsecutiveContinue).ToList();
        var single = Assert.Single(continues);
        Assert.Equal(TimeSpan.Parse("10:15"), TimeOf(single.At));

        // 第 1 节没有 ClassEnd（被继续提示替代）；第 2 节没有预备铃/预告/上课提示。
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "C1");
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PrepareBell && m.TimeLayoutItemId == "C2");
        Assert.DoesNotContain(moments, x => x.Kind == BellMomentKind.ClassOnNotice && x.TimeLayoutItemId == "C2");

        // 第 2 节真正的下课仍然存在，且带 120 秒延迟。
        var end = Assert.Single(moments.Where(m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "C2"));
        Assert.Equal(TimeSpan.Parse("11:07"), TimeOf(end.At));
    }

    [Fact]
    public void 连堂_最后一节不会被误判成连堂而丢掉放学事件()
    {
        var slots = new[] { Class(1, "08:00", "08:40"), Class(2, "08:40", "09:20") };
        var options = new BellTimelineOptions { ConsecutiveResolver = index => index == 2 };

        var moments = BellTimelineCalculator.Build(slots, options, Day);

        Assert.Empty(moments.Where(m => m.Kind == BellMomentKind.ConsecutiveContinue));
        Assert.Contains(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "C2");
    }

    [Fact]
    public void 三节连堂_中间一节不触发正式下课只在末节保留()
    {
        // 第 1 节连第 2 节、第 2 节连第 3 节。中间那节（C2）既不能响正式下课，
        // 也不能重复弹上课提示；只有末节 C3 保留带延迟的正式下课。
        var slots = new[]
        {
            Break("B0", "10:20", "10:30"),
            Class(1, "10:30", "11:05", 180),
            Break("B1", "11:05", "11:20"),
            Class(2, "11:20", "11:55", 180),
            Break("B2", "11:55", "12:10"),
            Class(3, "12:10", "12:45", 180)
        };
        var options = new BellTimelineOptions
        {
            ConsecutiveResolver = index => index is 1 or 2
        };

        var moments = BellTimelineCalculator.Build(slots, options, Day);

        // 中间节 C2 绝不能生成 ClassEnd（否则第二节下课铃误响）。
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "C2");
        // 中间节也不能重复弹正式上课提示。
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassOnNotice && m.TimeLayoutItemId == "C2");
        // 末节 C3 保留正式下课，带 120 秒延迟。
        var end = Assert.Single(moments.Where(m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "C3"));
        Assert.Equal(TimeSpan.Parse("12:47"), TimeOf(end.At));
        // 每个连结点各有一条「继续上课」。
        Assert.Equal(2, moments.Count(m => m.Kind == BellMomentKind.ConsecutiveContinue));
    }

    [Fact]
    public void 晚辅导_分段点发提示且不影响正常下课()
    {
        var slots = new[]
        {
            Break("B0", "17:35", "17:45"),
            Class(1, "17:45", "19:40", 0)
        };
        var options = new BellTimelineOptions { TutoringSplitResolver = index => index == 1 ? TimeSpan.Parse("19:00") : null };

        var moments = BellTimelineCalculator.Build(slots, options, Day);

        var split = Assert.Single(moments.Where(m => m.Kind == BellMomentKind.TutoringSplit));
        Assert.Equal(TimeSpan.Parse("19:00"), TimeOf(split.At));
        Assert.Equal(TimeSpan.Parse("19:42"), TimeOf(Assert.Single(
            moments.Where(m => m.Kind == BellMomentKind.ClassEnd)).At));
    }

    [Fact]
    public void 晚辅导_分段点不在本节内则忽略()
    {
        var slots = new[] { Class(1, "17:45", "19:40", 0) };
        var options = new BellTimelineOptions { TutoringSplitResolver = _ => TimeSpan.Parse("20:30") };

        Assert.DoesNotContain(BellTimelineCalculator.Build(slots, options, Day),
            m => m.Kind == BellMomentKind.TutoringSplit);
    }

    [Fact]
    public void 配置_按星期与节次匹配且可关闭()
    {
        var settings = new ClassFlowSettings
        {
            ConsecutiveLinks = { new ConsecutiveClassLink { Weekday = 2, ClassIndex = 4 } },
            TutoringBlocks = { new TutoringBlock { Weekday = 1, ClassIndex = 12, SplitTime = "19:00" } }
        };

        Assert.True(settings.IsConsecutive(2, 4));
        Assert.False(settings.IsConsecutive(3, 4));
        Assert.True(settings.IsContinuation(2, 5));
        Assert.False(settings.IsContinuation(2, 4));
        Assert.Equal(TimeSpan.Parse("19:00"), settings.GetTutoringSplit(1, 12));
        Assert.Null(settings.GetTutoringSplit(2, 12));

        settings.Enabled = false;
        Assert.False(settings.IsConsecutive(2, 4));
        Assert.Null(settings.GetTutoringSplit(1, 12));
    }

    [Fact]
    public void 配置_落盘后可读回()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClassExlandTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ClassFlowSettingsStore(Path.Combine(root, ClassFlowSettingsStore.FileName));
            store.Save(new ClassFlowSettings
            {
                ConsecutiveText = "继续上课",
                ConsecutiveLinks = { new ConsecutiveClassLink { Weekday = 2, ClassIndex = 4 } }
            });

            var loaded = store.Load();
            Assert.Equal("继续上课", loaded.ConsecutiveText);
            Assert.True(loaded.IsConsecutive(2, 4));
            Assert.True(loaded.Enabled);
            Assert.Equal(8, loaded.NoticeSeconds);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }
}

/// <summary>课节下拉的数据源：必须按“只数上课段”的序号给出时间，避免连错课。</summary>
public class ClassFlowPeriodCatalogTests
{
    [Fact]
    public void 周二的第5节是10点30分那节数学()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClassExlandTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var profile = Path.Combine(root, "YBH.json");
            File.WriteAllText(profile, """
            {
              "TimeLayouts": {
                "L1": {
                  "Name": "平日",
                  "Layouts": [
                    { "TimeType": 0, "StartTime": "07:40:00", "EndTime": "08:00:00" },
                    { "TimeType": 0, "StartTime": "08:00:00", "EndTime": "08:35:00" },
                    { "TimeType": 1, "StartTime": "08:35:00", "EndTime": "08:50:00" },
                    { "TimeType": 0, "StartTime": "08:50:00", "EndTime": "09:25:00" },
                    { "TimeType": 0, "StartTime": "09:40:00", "EndTime": "10:15:00" },
                    { "TimeType": 1, "StartTime": "10:15:00", "EndTime": "10:30:00" },
                    { "TimeType": 0, "StartTime": "10:30:00", "EndTime": "11:05:00" },
                    { "TimeType": 1, "StartTime": "11:05:00", "EndTime": "11:20:00" },
                    { "TimeType": 0, "StartTime": "11:20:00", "EndTime": "11:55:00" }
                  ]
                }
              },
              "ClassPlans": {
                "P1": {
                  "TimeLayoutId": "L1",
                  "IsEnabled": true,
                  "TimeRule": { "WeekDay": 2, "WeekCountDiv": 0, "WeekCountDivTotal": 2 }
                }
              }
            }
            """, Encoding.UTF8);

            var catalog = new ClassFlowPeriodCatalog(profile);
            var tuesday = catalog.ForWeekday(2);

            Assert.Equal(6, tuesday.Count);
            Assert.Equal("第 5 节　10:30–11:05", tuesday[4].Label);
            Assert.Equal("11:20–11:55", $"{tuesday[5].Start}–{tuesday[5].End}");
            Assert.Empty(catalog.ForWeekday(6));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
