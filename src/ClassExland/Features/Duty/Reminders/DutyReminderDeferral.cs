namespace ClassExland.Features.Duty.Reminders;

/// <summary>
/// 值日提醒延后窗口（如眼保健操 15:10-15:15）：ClassEnd 落在窗口内时先记下，
/// 等窗口结束（15:15）再弹，避免在眼保健操期间弹出值日提醒。
/// </summary>
public static class DutyReminderDeferral
{
    /// <summary>窗口格式 HH:mm-HH:mm（也接受 HH:mm:ss），左闭右开；命中时返回窗口结束时刻。</summary>
    public static bool TryGetDeferUntil(IEnumerable<string>? windows, DateTime now, out DateTime until)
    {
        until = default;
        if (windows is null) return false;
        foreach (var raw in windows)
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0) continue;
            var dash = text.IndexOf('-');
            if (dash <= 0) continue;
            if (!TimeSpan.TryParse(text[..dash].Trim(), out var start)) continue;
            if (!TimeSpan.TryParse(text[(dash + 1)..].Trim(), out var end)) continue;
            if (end <= start) continue;
            var tod = now.TimeOfDay;
            if (tod >= start && tod < end)
            {
                until = now.Date + end;
                return true;
            }
        }
        return false;
    }
}
