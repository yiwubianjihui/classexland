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
    "按真实课表边界显示当前课节/课间剩余时间，全时段可用，不受下课延迟影响。")]
public partial class CountdownComponent : ComponentBase<CountdownComponentSettings>
{
    private readonly IBellTimeline _bell;
    private readonly ILessonsService _lessonsService;
    private readonly IExactTimeService _time;
    private readonly IComponentsService _componentsService;
    private bool _settingsHooked;
    private bool _eventsHooked;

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
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookEvents();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UnhookEvents();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnBellMomentReached(object? sender, BellMoment e) => RefreshOnUiThread();

    private void OnVirtualStateChanged(object? sender, VirtualTimeState e) => RefreshOnUiThread();

    private void OnPostMainTimerTicked(object? sender, EventArgs e) => RefreshOnUiThread();

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => RefreshOnUiThread();

    /// <summary>
    /// 订阅必须挂在 attach/detach 上。宿主会长期持有组件实例（换布局时只是从视觉树摘掉），
    /// 构造期订阅、从不退订会让旧实例一直被 IBellTimeline / ILessonsService 的事件按住，
    /// 每秒唤醒一次并各自 Post 一次刷新——现场表现就是切过几次布局后主界面越来越卡。
    /// </summary>
    private void HookEvents()
    {
        try
        {
            if (!_eventsHooked)
            {
                _bell.MomentReached += OnBellMomentReached;
                _bell.VirtualStateChanged += OnVirtualStateChanged;
                _lessonsService.PostMainTimerTicked += OnPostMainTimerTicked;
                _eventsHooked = true;
            }
        }
        catch
        {
            // 事件订阅失败不应导致插件被禁用。
        }
        HookSettings();
    }

    private void UnhookEvents()
    {
        try
        {
            if (_eventsHooked)
            {
                _bell.MomentReached -= OnBellMomentReached;
                _bell.VirtualStateChanged -= OnVirtualStateChanged;
                _lessonsService.PostMainTimerTicked -= OnPostMainTimerTicked;
                _eventsHooked = false;
            }
        }
        catch
        {
            // 退订失败只影响本次实例，不影响宿主。
        }
        UnhookSettings();
    }

    private void HookSettings()
    {
        if (_settingsHooked || Settings == null) return;
        Settings.PropertyChanged += OnSettingsPropertyChanged;
        _settingsHooked = true;
    }

    private void UnhookSettings()
    {
        if (!_settingsHooked || Settings == null) return;
        Settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settingsHooked = false;
    }

    private void RefreshOnUiThread() => Dispatcher.UIThread.Post(Refresh);

    /// <summary>普通模式沿用主题字号；大号模式（晚间食紧凑倒计时）放大数字并加宽留白。</summary>
    private void ApplyAppearance()
    {
        if (Settings == null) return;
        LabelText.IsVisible = Settings.ShowLabel;
        if (Settings.LargeMode)
        {
            var fs = Math.Clamp(Settings.LargeFontSize, 24, 160);
            ValueText.FontSize = fs;
            TitleText.FontSize = Math.Round(fs * 0.42);
            LabelText.FontSize = Math.Round(fs * 0.42);
            RootCard.Padding = new Thickness(22, 10);
            RootCard.CornerRadius = new CornerRadius(18);
        }
        else
        {
            ValueText.ClearValue(TextBlock.FontSizeProperty);
            TitleText.ClearValue(TextBlock.FontSizeProperty);
            LabelText.ClearValue(TextBlock.FontSizeProperty);
            RootCard.Padding = new Thickness(10, 4);
            RootCard.CornerRadius = new CornerRadius(8);
        }
    }

    private void Refresh()
    {
        try
        {
            // 只在仍挂在视觉树上时补订阅：宿主可能晚于 attach 才注入 Settings。
            if (_eventsHooked) HookSettings();
            if (Settings == null) return;

            var local = _time.GetCurrentLocalDateTime();
            var now = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local));
            var managementMode = _componentsService.IsManagementMode;
            var shouldShow = CountdownComponentPolicy.ShouldShow(local, managementMode);
            // 只认物理 CurrentSegment；虚拟状态可能仍停留在已结束的课节，不能用于倒计时边界。
            var view = shouldShow
                ? CountdownComponentPolicy.Resolve(_bell.CurrentSegment, now)
                : null;

            TitleText.Text = string.IsNullOrWhiteSpace(Settings.Title) ? "剩余" : Settings.Title;
            LabelText.Text = view?.Label ?? "";
            ValueText.Text = view == null
                ? "--:--"
                : CountdownCalculator.Format(view.Remaining);
            ApplyAppearance();
            // 普适模式：没有正在进行的课节/课间时不占位置；编辑模式仍保留占位以便调整布局。
            RootCard.IsVisible = shouldShow && (view is not null || managementMode);
        }
        catch
        {
            // 刷新异常不应导致插件被禁用；保持上一次渲染结果。
        }
    }
}

/// <summary>倒计时组件的普适显示策略与物理边界计算。</summary>
public static class CountdownComponentPolicy
{
    /// <summary>
    /// 任意时间段都允许显示；真正有没有课节可倒计时由 <see cref="Resolve"/> 决定，
    /// 这样同一组件在全校所有课表都能用，而不是只服务晚间食。
    /// </summary>
    public static bool ShouldShow(DateTime local, bool isManagementMode) => true;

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
