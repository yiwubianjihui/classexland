using ClassExland.Features.Duty.Models;
using Xunit;

namespace ClassExland.Tests;

public sealed class ActivityReminderTests
{
    [Fact]
    public void DisabledAdvanceNoticeFiresAtExactReminderTime()
    {
        var now = new DateTime(2026, 11, 28, 16, 20, 0);

        var fireAt = ActivitySettings.GetFireAt(now, TimeSpan.Parse("16:25:00"), false, 10);

        Assert.Equal(new DateTime(2026, 11, 28, 16, 25, 0), fireAt);
    }

    [Fact]
    public void EnabledAdvanceNoticeFiresBeforeReminderTime()
    {
        var now = new DateTime(2026, 11, 28, 16, 0, 0);

        var fireAt = ActivitySettings.GetFireAt(now, TimeSpan.Parse("16:25:00"), true, 10);

        Assert.Equal(new DateTime(2026, 11, 28, 16, 15, 0), fireAt);
    }

    [Fact]
    public void ZeroAdvanceMinutesFiresAtExactReminderTime()
    {
        var now = new DateTime(2026, 11, 28, 16, 20, 0);

        var fireAt = ActivitySettings.GetFireAt(now, TimeSpan.Parse("16:25:00"), true, 0);

        Assert.Equal(new DateTime(2026, 11, 28, 16, 25, 0), fireAt);
    }

    [Fact]
    public void ActivityOptionsLoadExactReminderMode()
    {
        var root = Path.Combine(Path.GetTempPath(), "classexland-activity-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var activities = Path.Combine(root, "activities.json");
            var options = Path.Combine(root, "activity-options.json");
            File.WriteAllText(activities, "[]");
            File.WriteAllText(options, "{\"EnableAdvanceNotice\":false,\"AdvanceMinutes\":10}");

            var settings = ActivitySettings.LoadFromFile(activities, options);

            Assert.False(settings.EnableAdvanceNotice);
            Assert.Equal(10, settings.AdvanceMinutes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
