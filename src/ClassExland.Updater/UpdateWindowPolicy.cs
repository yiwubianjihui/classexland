namespace ClassExland.Updater;

public enum UpdateTimeState { None, OnClass, PrepareOnClass, Breaking, AfterSchool }

public sealed record UpdateScheduleSnapshot(UpdateTimeState State, DateTimeOffset Now, DateTimeOffset? NextPrepareBell);

public interface IUpdateSchedule
{
    UpdateScheduleSnapshot Snapshot();
}

public static class UpdateWindowPolicy
{
    public static readonly TimeSpan PrepareGuard = TimeSpan.FromSeconds(60);

    public static bool CanApply(UpdateScheduleSnapshot snapshot, bool restartNow)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (restartNow) return true;
        if (snapshot.State is UpdateTimeState.OnClass or UpdateTimeState.PrepareOnClass) return false;
        if (snapshot.State is not (UpdateTimeState.Breaking or UpdateTimeState.AfterSchool)) return false;
        return snapshot.NextPrepareBell is not { } next || next - snapshot.Now > PrepareGuard;
    }

    /// <summary>自动更新不得跨越预备铃保护边界；显式立即更新不受此限制。</summary>
    public static DateTimeOffset? GetSwitchDeadline(UpdateScheduleSnapshot snapshot, bool restartNow)
        => !restartNow && snapshot.NextPrepareBell is { } next ? next - PrepareGuard : null;
}
