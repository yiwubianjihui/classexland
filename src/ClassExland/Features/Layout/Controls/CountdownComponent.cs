using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClassExland.Contracts;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;

namespace ClassExland.Features.Layout.Controls;

[ComponentInfo("D51B6F4C-7A2E-4D69-9F3B-6C8A1E5D47A2", "整课节倒计时", "\uE823",
    "仅平日晚间食（17:05-17:45）按真实课表边界显示剩余时间，不受下课延迟影响。")]
public partial class CountdownComponent : ComponentBase<CountdownComponentSettings>
{
    private readonly IBellTimeline _bell;
    private readonly ILessonsService _lessonsService;
    private readonly IExactTimeService _time;
    private readonly IComponentsService _componentsService;
    private bool _settingsHooked;

    public CountdownComponent(
        IBellTimeline bell,
        ILessonsService lessonsService,
        IExactTimeService time,
        IComponentsService componentsService)
    {
        _bell = bell;
        _lessonsService = lessonsService;
        _time = time;
        _componentsService = componentsService;
        InitializeComponent();

        try
        {
            _bell.MomentReached += OnBellMomentReached;
            _bell.VirtualStateChanged += OnVirtualStateChanged;
            _lessonsService.PostMainTimerTicked += OnPostMainTimerTicked;
        }
        catch
        {
            // 事件订阅失败不应导致插件被禁用。
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookSettings();
        Refresh();
    }

    private void OnBellMomentReached(object? sender, BellMoment e) => RefreshOnUiThread();

    private void OnVirtualStateChanged(object? sender, VirtualTimeState e) => RefreshOnUiThread();

    private void OnPostMainTimerTicked(object? sender, EventArgs e) => RefreshOnUiThread();

    private void HookSettings()
    {
        if (_settingsHooked || Settings == null) return;
        Settings.PropertyChanged += (_, _) => RefreshOnUiThread();
        _settingsHooked = true;
    }

    private void RefreshOnUiThread() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        try
        {
            HookSettings();
            if (Settings == null) return;

            var local = _time.GetCurrentLocalDateTime();
            var now = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local));
            var shouldShow = CountdownComponentPolicy.ShouldShow(local, _componentsService.IsManagementMode);
            // 只认物理 CurrentSegment；虚拟状态可能仍停留在已结束的课节，不能用于倒计时边界。
            var view = shouldShow
                ? CountdownComponentPolicy.Resolve(_bell.CurrentSegment, now)
                : null;

            TitleText.Text = string.IsNullOrWhiteSpace(Settings.Title) ? "剩余" : Settings.Title;
            LabelText.Text = view?.Label ?? "";
            ValueText.Text = view == null
                ? "--:--"
                : CountdownCalculator.Format(view.Remaining);
            RootCard.IsVisible = shouldShow;
        }
        catch
        {
            // 刷新异常不应导致插件被禁用；保持上一次渲染结果。
        }
    }
}

/// <summary>倒计时组件的晚间食显示策略与物理边界计算。</summary>
public static class CountdownComponentPolicy
{
    private static readonly TimeSpan DinnerStart = new(17, 5, 0);
    private static readonly TimeSpan DinnerEnd = new(17, 45, 0);

    public static bool ShouldShow(DateTime local, bool isManagementMode) =>
        isManagementMode
        || (local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)
            && local.TimeOfDay >= DinnerStart
            && local.TimeOfDay < DinnerEnd);

    public static CountdownView? Resolve(TimelineSegment? currentSegment, DateTimeOffset now)
    {
        if (currentSegment == null || now < currentSegment.Start || now >= currentSegment.End) return null;

        var remaining = TimeSpan.FromSeconds(Math.Ceiling((currentSegment.End - now).TotalSeconds));
        return new CountdownView(
            currentSegment.Kind,
            currentSegment.StableId,
            remaining,
            currentSegment.End,
            currentSegment.Kind == VirtualTimeState.OnClass ? "本课节" : "课间");
    }
}
