using System.Runtime.CompilerServices;
using ClassExland.Contracts;
using ClassExland.Features.Duty;
using ClassExland.Features.Duty.Models;
using ClassExland.Features.Duty.Services;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 值日「无人整行隐藏」的状态维护（Task D1）：必须是单例服务负责，组件实例只做渲染。
/// </summary>
public class DutyRulesetMonitorTests
{
    private static DutyService NewService(DutySettings settings, out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "ce-duty-ruleset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        var paths = new PluginPaths(Path.Combine(root, "config"));
        settings.ConfigPath = paths.Get(ConfigFiles.Duty);
        return new DutyService(paths, settings, NullLogger<DutyService>.Instance);
    }

    /// <summary>把「今天」打开、时段铺满全天，让 CurrentAt 一定能取到当前时段。</summary>
    private static DutySettings AllDaySettings(string persons)
    {
        var weekday = (int)DateTime.Today.DayOfWeek;
        var weekDays = new bool[7];
        weekDays[weekday] = true;
        return new DutySettings
        {
            Enabled = true,
            EnableHolidaySkip = false,
            Plans =
            {
                new DutyPlan
                {
                    Name = "值日表",
                    Enabled = true,
                    WeekDays = weekDays,
                    TimeSlots = { new TimeSlot { Label = "全天", Start = new TimeSpan(0, 0, 0), End = new TimeSpan(23, 59, 59) } },
                    Items = { new DutyItem { Project = "黑板", Persons = persons, SlotLabel = "全天", Weekday = -1 } }
                }
            }
        };
    }

    [Fact]
    public void 没有时段时判为无人()
        => Assert.False(DutyRulesetMonitor.EvaluateHasPeople(null));

    [Fact]
    public void 时段存在但人员空白时判为无人()
    {
        var view = new DutyView("上午", DateOnly.FromDateTime(DateTime.Today), new[]
        {
            new DutyItemView("黑板", new[] { new DutyPerson(""), new DutyPerson("  ") })
        });
        Assert.False(DutyRulesetMonitor.EvaluateHasPeople(view));
    }

    [Fact]
    public void 有任一实名人员时判为有人()
    {
        var view = new DutyView("上午", DateOnly.FromDateTime(DateTime.Today), new[]
        {
            new DutyItemView("黑板", Array.Empty<DutyPerson>()),
            new DutyItemView("走廊", new[] { new DutyPerson("张三") })
        });
        Assert.True(DutyRulesetMonitor.EvaluateHasPeople(view));
    }

    [Fact]
    public void 无人时监控写入无人状态且不重复通知()
    {
        var state = new DutyRulesetState();
        var monitor = new DutyRulesetMonitor(
            new ServiceCollection().BuildServiceProvider(),
            NewService(AllDaySettings("   "), out _), state);

        // 初值就是「无人」，本次没有变化，因此不该通知规则集刷新。
        Assert.False(monitor.Refresh());
        Assert.False(state.HasPeople);
        Assert.False(monitor.Refresh());
    }

    [Fact]
    public void 配置改人后监控立即双向翻转状态()
    {
        var settings = AllDaySettings("   ");
        var service = NewService(settings, out _);
        var state = new DutyRulesetState();
        var monitor = new DutyRulesetMonitor(new ServiceCollection().BuildServiceProvider(), service, state);
        Assert.False(monitor.Refresh());

        service.Settings.Plans[0].Items[0].Persons = "张三";
        Assert.True(monitor.Refresh());
        Assert.True(state.HasPeople);

        service.Settings.Plans[0].Items[0].Persons = "";
        Assert.True(monitor.Refresh());
        Assert.False(state.HasPeople);
    }

    [Fact]
    public void 值日设置变更会自动触发一次刷新()
    {
        var settings = AllDaySettings("张三");
        var service = NewService(settings, out _);
        service.Settings.Enabled = false;   // 先整体关闭，首帧应为无人
        var state = new DutyRulesetState();
        var monitor = new DutyRulesetMonitor(new ServiceCollection().BuildServiceProvider(), service, state);
        monitor.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.False(state.HasPeople);

        service.Settings.Enabled = true;    // DutySettings.PropertyChanged -> 监控自己重算，无需组件参与
        Assert.True(state.HasPeople);

        monitor.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    [Fact]
    public void 未启动或重复启停都安全()
    {
        var monitor = new DutyRulesetMonitor(new ServiceCollection().BuildServiceProvider(),
            NewService(AllDaySettings("张三"), out _), new DutyRulesetState());

        // 宿主可能只调一次 Start，也可能在卸载时再调 Stop；两次都不该抛异常。
        monitor.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        monitor.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        monitor.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        monitor.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        monitor.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    [Fact]
    public void 值日组件不再维护全局规则集状态()
    {
        var component = SourceOf("src/ClassExland/Features/Duty/Controls/DutyComponent.cs");
        Assert.DoesNotContain("NotifyRulesetChanged", component, StringComparison.Ordinal);
        Assert.DoesNotContain("_rulesetState.Update", component, StringComparison.Ordinal);
        Assert.DoesNotContain("DutyRulesetState rulesetState", component, StringComparison.Ordinal);
    }

    [Fact]
    public void 组件订阅挂在attach与detach且构造函数不再订阅宿主事件()
    {
        foreach (var (path, ctorMarker) in new[]
        {
            ("src/ClassExland/Features/Duty/Controls/DutyComponent.cs", "public DutyComponent("),
            ("src/ClassExland/Features/Layout/Controls/CountdownComponent.cs", "public CountdownComponent(")
        })
        {
            var code = SourceOf(path);
            Assert.Contains("protected override void OnDetachedFromVisualTree", code, StringComparison.Ordinal);
            Assert.Contains("UnhookEvents();", code, StringComparison.Ordinal);
            Assert.Contains("PostMainTimerTicked -= OnPostMainTimerTicked", code, StringComparison.Ordinal);
            Assert.Contains("MomentReached -= OnBellMomentReached", code, StringComparison.Ordinal);
            Assert.Contains("PropertyChanged -= On", code, StringComparison.Ordinal);

            var start = code.IndexOf(ctorMarker, StringComparison.Ordinal);
            var end = code.IndexOf("protected override void OnAttachedToVisualTree", start, StringComparison.Ordinal);
            Assert.True(start > 0 && end > start, $"{path} 找不到构造函数边界");
            Assert.DoesNotContain("+=", code.Substring(start, end - start), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void 监控已注册为宿主服务()
    {
        var registration = SourceOf("src/ClassExland/Features/Duty/DutyRegistration.cs");
        Assert.Contains("AddSingleton<DutyRulesetMonitor>()", registration, StringComparison.Ordinal);
        Assert.Contains("AddSingleton<IHostedService>(sp => sp.GetRequiredService<DutyRulesetMonitor>())",
            registration, StringComparison.Ordinal);
    }

    private static string SourceOf(string relativePath)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), relativePath));

    private static string FindRepoRoot([CallerFilePath] string sourcePath = "")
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
