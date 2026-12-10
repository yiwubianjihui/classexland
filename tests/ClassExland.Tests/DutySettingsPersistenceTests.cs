using ClassExland.Features.Duty.Models;
using ClassExland.Features.Duty.Reminders;
using ClassExland.Features.Duty.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClassExland.Tests;

public sealed class DutySettingsPersistenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-duty-settings-" + Guid.NewGuid().ToString("N"));

    public DutySettingsPersistenceTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void 全局开关与嵌套表格变化都会自动保存()
    {
        var duty = new DutySettings();
        var plan = new DutyPlan();
        var item = new DutyItem();
        plan.Items.Add(item);
        duty.Plans.Add(plan);
        var activity = new ActivitySettings();
        var saves = 0;
        using var persistence = new DutySettingsPersistence(duty, activity, () => saves++);

        duty.EnableTtsSpeech = true;
        Assert.Equal(1, saves);

        item.RemindEnabled = false;
        Assert.Equal(2, saves);

        plan.TimeSlots.Add(new TimeSlot { Label = "晚自习" });
        Assert.Equal(3, saves);

        activity.EnableAdvanceNotice = false;
        Assert.Equal(4, saves);
    }

    [Fact]
    public void 离页刷新与释放后不再监听()
    {
        var duty = new DutySettings();
        var activity = new ActivitySettings();
        var saves = 0;
        var persistence = new DutySettingsPersistence(duty, activity, () => saves++);

        persistence.Flush();
        Assert.Equal(1, saves);
        persistence.Dispose();
        duty.EnableClassEndReminder = false;
        Assert.Equal(1, saves);
    }

    [Fact]
    public void 设置页自动保存会真实写入值日与活动文件()
    {
        var paths = new Infra.PluginPaths(_root);
        var duty = new DutySettings();
        var dutyService = new DutyService(paths, duty, NullLogger<DutyService>.Instance);
        var activitySettings = ActivityService.Load(paths);
        var activityService = new ActivityService(paths, activitySettings, NullLogger<ActivityService>.Instance);
        using var persistence = new DutySettingsPersistence(duty, activitySettings, () =>
        {
            dutyService.Save();
            activityService.Save();
        });

        duty.ReminderTitle = "今日值日提醒";
        duty.MaskDurationSeconds = 8;
        activitySettings.AdvanceMinutes = 25;
        persistence.Flush();

        var savedDuty = DutyService.Load(paths);
        var savedActivity = ActivityService.Load(paths);
        Assert.Equal("今日值日提醒", savedDuty.ReminderTitle);
        Assert.Equal(8, savedDuty.MaskDurationSeconds);
        Assert.Equal(25, savedActivity.AdvanceMinutes);
    }

    [Fact]
    public void 已移除没有消费者的无效开关()
    {
        Assert.Null(typeof(DutySettings).GetProperty("EnableChecklist"));
        Assert.Null(typeof(DutySettings).GetProperty("EnableLuckyPicker"));
        Assert.NotNull(typeof(DutySettings).GetProperty("ReminderTitle"));
    }

    [Fact]
    public void 提醒标题和模板有实际消费者()
    {
        var settings = new DutySettings { ReminderTitle = " 今日值日 ", ReminderTemplate = "请完成：{items}" };

        Assert.Equal("今日值日", DutyReminderText.ResolveTitle(settings));
        Assert.Equal("请完成：扫地", DutyReminderText.BuildBody(settings, "扫地"));
        Assert.Equal("值日提醒", DutyReminderText.ResolveTitle(new DutySettings { ReminderTitle = " " }));
    }

    [Fact]
    public void 关闭值日后隐藏设置页组件与提醒()
    {
        var settings = new DutySettings { Enabled = false };
        var component = new DutyComponentSettings();

        Assert.False(DutyFeaturePolicy.IsSettingsPageVisible(settings));
        Assert.False(DutyFeaturePolicy.IsComponentVisible(settings, component, ClassIsland.Shared.Enums.TimeState.Breaking, false));
        Assert.False(DutyFeaturePolicy.CanShowDutyReminder(settings));
        Assert.False(DutyFeaturePolicy.CanShowClassEndReminder(settings));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
