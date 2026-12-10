namespace ClassExland.Features.Remote;

/// <summary>轻量状态组件的纯展示映射；不依赖 Avalonia 或宿主对象，便于单测。</summary>
public readonly record struct RemoteStatusView(string Icon, string Text);

public static class RemoteStatusText
{
    /// <summary>
    /// 上课课表右侧的短文字：同步中 / 新版本 / 待审 / 失败 / 已同步 / 已停用。
    /// <c>UpdateAvailable</c> 不再借用「同步中」：它表示云端有一个还没落地的新版本，
    /// 与「正在同步」是两件事，混在一起会让用户以为每次轮询都在同步（1.0.0.44 现场反馈）。
    /// 空闲与已停用共用「已同步」图标语义，避免占用额外宽度。
    /// </summary>
    public static RemoteStatusView Map(SyncState state) => state switch
    {
        SyncState.Syncing => new RemoteStatusView("↻", "同步中"),
        SyncState.UpdateAvailable => new RemoteStatusView("↑", "新版本"),
        SyncState.Pending => new RemoteStatusView("◷", "待审"),
        SyncState.Failed => new RemoteStatusView("!", "失败"),
        SyncState.Uploaded => new RemoteStatusView("✓", "已同步"),
        SyncState.UpToDate => new RemoteStatusView("✓", "已同步"),
        SyncState.Disabled => new RemoteStatusView("–", "已停用"),
        _ => new RemoteStatusView("✓", "已同步")
    };

    /// <summary>
    /// 是否为「一闪而过」的瞬时状态：这类状态要连续观察到一段时间才允许上屏，
    /// 稳定状态（待审 / 失败 / 已同步）则立即生效，避免真实故障被驻留逻辑Delay。
    /// </summary>
    public static bool IsTransient(SyncState state)
        => state is SyncState.Syncing or SyncState.UpdateAvailable;
}

/// <summary>
/// 状态文本驻留器：抑制轮询边界造成的文字抖动。
/// 瞬时视图必须连续保持 <see cref="Dwell"/> 才替换当前显示；期间只要出现一次稳定视图就立刻切换并清空候选。
/// 纯逻辑、可注入时间，供组件与单测共用。
/// </summary>
public sealed class RemoteStatusDwell
{
    public RemoteStatusDwell(TimeSpan dwell) => Dwell = dwell;

    public TimeSpan Dwell { get; }

    private RemoteStatusView _shown;
    private RemoteStatusView? _candidate;
    private DateTimeOffset? _candidateSince;
    private bool _hasShown;

    /// <summary>当前应显示的视图。</summary>
    public RemoteStatusView Shown => _shown;

    /// <summary>
    /// 喂入一次观察结果，返回应当显示的视图。
    /// <paramref name="transient"/> 为 false 时立即生效（真实状态不该被延迟隐藏）。
    /// </summary>
    public RemoteStatusView Accept(RemoteStatusView view, bool transient, DateTimeOffset now)
    {
        if (!_hasShown)
        {
            _hasShown = true;
            _shown = view;
            _candidate = null;
            _candidateSince = null;
            return _shown;
        }

        if (view == _shown)
        {
            _candidate = null;
            _candidateSince = null;
            return _shown;
        }

        if (!transient)
        {
            _shown = view;
            _candidate = null;
            _candidateSince = null;
            return _shown;
        }

        if (_candidate != view)
        {
            _candidate = view;
            _candidateSince = now;
            return _shown;
        }

        if (_candidateSince is { } since && now - since >= Dwell)
        {
            _shown = view;
            _candidate = null;
            _candidateSince = null;
        }
        return _shown;
    }
}
