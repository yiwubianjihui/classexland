using ClassExland.Contracts;

namespace ClassExland.Features.Layout;

public sealed record CountdownView(
    VirtualTimeState Kind,
    string StableId,
    TimeSpan Remaining,
    DateTimeOffset End,
    string Label);

public static class CountdownCalculator
{
    public static CountdownView? Resolve(
        IReadOnlyList<TimelineSegment> segments,
        DateTimeOffset now,
        VirtualTimeState state)
    {
        if (segments == null || segments.Count == 0 || state == VirtualTimeState.AfterSchool) return null;

        var ordered = segments.OrderBy(s => s.Start).ToArray();
        var current = ordered.FirstOrDefault(s => s.Start <= now && now < s.End);
        TimelineSegment? target = state switch
        {
            VirtualTimeState.PrepareOnClass => current?.Kind == VirtualTimeState.OnClass
                ? current
                : ordered.FirstOrDefault(s => s.Kind == VirtualTimeState.OnClass && s.Start > now),
            VirtualTimeState.OnClass => current?.Kind == VirtualTimeState.OnClass
                ? current
                : ordered.LastOrDefault(s => s.Kind == VirtualTimeState.OnClass && s.Start <= now)
                  ?? ordered.FirstOrDefault(s => s.Kind == VirtualTimeState.OnClass && s.Start > now),
            VirtualTimeState.Breaking => current?.Kind == VirtualTimeState.Breaking
                ? current
                : ordered.LastOrDefault(s => s.Kind == VirtualTimeState.Breaking && s.Start <= now)
                  ?? ordered.FirstOrDefault(s => s.Kind == VirtualTimeState.Breaking && s.Start > now),
            _ => current ?? ordered.FirstOrDefault(s => s.Start > now)
        };

        if (target == null) return null;
        var boundary = state == VirtualTimeState.PrepareOnClass && current?.Kind != VirtualTimeState.OnClass
            ? target.Start
            : target.End;
        var remaining = boundary - now;
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        remaining = TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds));

        return new CountdownView(
            target.Kind,
            target.StableId,
            remaining,
            boundary,
            target.Kind == VirtualTimeState.OnClass ? "本课节" : "课间");
    }

    public static string Format(TimeSpan remaining)
    {
        var totalSeconds = Math.Max(0, (long)Math.Ceiling(remaining.TotalSeconds));
        if (totalSeconds >= 3600)
            return $"{(int)(totalSeconds / 3600)}:{(int)(totalSeconds / 60 % 60):00}:{totalSeconds % 60:00}";
        return $"{(int)(totalSeconds / 60):00}:{totalSeconds % 60:00}";
    }
}
