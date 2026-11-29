using ClassExland.Contracts;
using ClassExland.Features.Duty.Reminders;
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
}
