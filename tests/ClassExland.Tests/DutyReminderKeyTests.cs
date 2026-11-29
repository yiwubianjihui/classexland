using ClassExland.Contracts;
using ClassExland.Features.Duty.Models;
using ClassExland.Features.Duty.Reminders;
using ClassIsland.Shared.Enums;
using Xunit;

namespace ClassExland.Tests;

public class DutyReminderKeyTests
{
    [Fact]
    public void SameDateAndStableSlotShareKey()
    {
        var first = new BellMoment(
            new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(8)),
            BellMomentKind.ClassEnd, "time-key", null, 0)
        {
            StableId = "class:layout|slot:3"
        };
        var replay = first with { At = first.At.AddSeconds(1) };

        Assert.Equal(DutyReminderKeys.Create(first), DutyReminderKeys.Create(replay));
    }

    [Fact]
    public void DifferentDateOrStableSlotHasDifferentKey()
    {
        var first = new BellMoment(
            new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(8)),
            BellMomentKind.ClassEnd, "time-key", null, 0)
        {
            StableId = "class:layout|slot:3"
        };
        var nextSlot = first with { StableId = "class:layout|slot:4" };
        var nextDay = first with { At = first.At.AddDays(1) };

        Assert.NotEqual(DutyReminderKeys.Create(first), DutyReminderKeys.Create(nextSlot));
        Assert.NotEqual(DutyReminderKeys.Create(first), DutyReminderKeys.Create(nextDay));
    }

    [Fact]
    public void DisabledDutyHidesSettingsComponentAndAllReminders()
    {
        var duty = new DutySettings { Enabled = false, EnableClassEndReminder = true };
        var component = new DutyComponentSettings();

        Assert.False(DutyFeaturePolicy.IsSettingsPageVisible(duty));
        Assert.False(DutyFeaturePolicy.IsComponentVisible(duty, component, TimeState.Breaking, isManagementMode: true));
        Assert.False(DutyFeaturePolicy.CanShowDutyReminder(duty));
        Assert.False(DutyFeaturePolicy.CanShowClassEndReminder(duty));
    }

    [Fact]
    public void ClassEndReminderRequiresBothDutyAndReminderSwitches()
    {
        var duty = new DutySettings { Enabled = true, EnableClassEndReminder = false };

        Assert.False(DutyFeaturePolicy.CanShowClassEndReminder(duty));
        Assert.True(DutyFeaturePolicy.CanShowDutyReminder(duty));

        duty.EnableClassEndReminder = true;
        Assert.True(DutyFeaturePolicy.CanShowClassEndReminder(duty));
    }

    [Fact]
    public void EnabledDutyKeepsExistingComponentVisibilityRules()
    {
        var duty = new DutySettings { Enabled = true };
        var component = new DutyComponentSettings();

        Assert.True(DutyFeaturePolicy.IsComponentVisible(duty, component, TimeState.Breaking, isManagementMode: false));
        Assert.False(DutyFeaturePolicy.IsComponentVisible(duty, component, TimeState.OnClass, isManagementMode: false));
        Assert.True(DutyFeaturePolicy.IsComponentVisible(duty, component, TimeState.OnClass, isManagementMode: true));
        Assert.False(DutyFeaturePolicy.IsComponentVisible(duty, component, TimeState.AfterSchool, isManagementMode: false));
    }
}
