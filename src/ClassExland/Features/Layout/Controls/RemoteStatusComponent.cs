using Avalonia.Threading;
using ClassExland.Features.Remote;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;

namespace ClassExland.Features.Layout.Controls;

/// <summary>
/// 上课课表最右侧的远程状态：图标 + 短文字，只读、不弹窗、不阻塞 UI。
/// 刷新跟随宿主主计时器，但最多每 RefreshSeconds（5~10 秒）读一次状态。
/// 所有宿主回调都 try/catch，异常只写日志，避免宿主自动禁用插件。
/// </summary>
[ComponentInfo("C4F2A8B1-9D37-4E6A-8B15-2F70D9A3C6E4", "远程同步状态", "\uE823",
    "在上课课表右侧常驻显示已同步 / 同步中 / 待审 / 失败，不弹通知。")]
public partial class RemoteStatusComponent : ComponentBase<RemoteStatusComponentSettings>
{
    /// <summary>瞬时状态（同步中 / 新版本）至少要连续观察到这么久才上屏，避免轮询边界抖动。</summary>
    private static readonly TimeSpan TextDwell = TimeSpan.FromSeconds(12);

    private readonly IRemoteSyncService? _remote;
    private readonly ILessonsService? _lessons;
    private readonly LayoutLog? _log;
    private readonly RemoteStatusDwell _dwell = new(TextDwell);
    private DateTimeOffset _lastRefresh;
    private bool _attached;
    private bool _settingsHooked;
    private bool _tickHooked;

    public RemoteStatusComponent(IServiceProvider services)
    {
        try
        {
            // 延迟解析：AddLayout() 早于 AddRemoteSync()，构造期不能硬依赖远程服务。
            _remote = services.GetService(typeof(IRemoteSyncService)) as IRemoteSyncService;
            _lessons = services.GetService(typeof(ILessonsService)) as ILessonsService;
            _log = services.GetService(typeof(LayoutLog)) as LayoutLog;
            InitializeComponent();
        }
        catch (Exception ex)
        {
            Warn("远程状态组件初始化失败：" + ex.GetType().Name);
        }
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        HookEvents();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        UnhookEvents();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPostMainTimerTicked(object? sender, EventArgs e)
    {
        try
        {
            if (!_attached) return;
            var seconds = Math.Clamp(Settings?.RefreshSeconds ?? 5, 5, 10);
            if (DateTimeOffset.UtcNow - _lastRefresh < TimeSpan.FromSeconds(seconds)) return;
            Dispatcher.UIThread.Post(Refresh);
        }
        catch (Exception ex)
        {
            Warn("远程状态组件计时回调异常：" + ex.GetType().Name);
        }
    }

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        try { Dispatcher.UIThread.Post(Refresh); } catch { /* 跨线程刷新失败保持原状 */ }
    }

    /// <summary>订阅集中在 attach 时：宿主会长期持有组件实例，构造期订阅会在换布局时留下泄漏。</summary>
    private void HookEvents()
    {
        try
        {
            if (!_tickHooked && _lessons is not null)
            {
                _lessons.PostMainTimerTicked += OnPostMainTimerTicked;
                _tickHooked = true;
            }
        }
        catch (Exception ex)
        {
            Warn("远程状态组件订阅主计时器失败：" + ex.GetType().Name);
        }

        if (_settingsHooked || Settings is null) return;
        try
        {
            Settings.PropertyChanged += OnSettingsPropertyChanged;
            _settingsHooked = true;
        }
        catch (Exception ex)
        {
            Warn("远程状态组件设置订阅失败：" + ex.GetType().Name);
        }
    }

    private void UnhookEvents()
    {
        try
        {
            if (_tickHooked && _lessons is not null)
            {
                _lessons.PostMainTimerTicked -= OnPostMainTimerTicked;
                _tickHooked = false;
            }
        }
        catch (Exception ex)
        {
            Warn("远程状态组件取消订阅主计时器失败：" + ex.GetType().Name);
        }

        if (!_settingsHooked || Settings is null) return;
        try
        {
            Settings.PropertyChanged -= OnSettingsPropertyChanged;
            _settingsHooked = false;
        }
        catch (Exception ex)
        {
            Warn("远程状态组件取消设置订阅失败：" + ex.GetType().Name);
        }
    }

    private void Refresh()
    {
        try
        {
            if (!_attached || Settings is null) return;
            _lastRefresh = DateTimeOffset.UtcNow;

            var state = _remote?.Status.SyncState ?? SyncState.Idle;
            // 稳定状态直接换字；瞬时状态要连续保持 TextDwell 才换，避免「同步中」一闪一闪。
            var view = _dwell.Accept(RemoteStatusText.Map(state), RemoteStatusText.IsTransient(state),
                DateTimeOffset.UtcNow);
            IconText.Text = Settings.ShowIcon ? view.Icon : "";
            StateText.Text = view.Text;
        }
        catch (Exception ex)
        {
            // 状态读取失败保持上一次渲染，异常绝不冒泡到宿主计时器。
            Warn("远程状态刷新失败：" + ex.GetType().Name);
        }
    }

    private void Warn(string message)
    {
        try { _log?.Warn(message); } catch { /* 日志失败忽略 */ }
    }
}
