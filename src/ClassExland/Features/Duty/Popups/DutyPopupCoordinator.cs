// Duty popup coordination for ClassExland. The popup implementation is adapted
// from ClassIsland.DutyRoster, Copyright (c) 2026 GordonYoung, under the MIT License.
// The full license notice is in Features/Duty/ThirdPartyNotices/DutyRoster.txt.

using Avalonia.Threading;
using ClassExland.Contracts;
using ClassExland.Features.Duty.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Duty.Popups;

/// <summary>
/// 值日弹窗的单例协调器。所有窗口操作都切回 Avalonia UI 线程。
/// </summary>
public sealed class DutyPopupCoordinator : IHostedService, IDisposable
{
    private readonly DutySettings _settings;
    private readonly ILogger<DutyPopupCoordinator> _logger;

    private DutyPopupWindow? _window;
    private volatile bool _stopped;

    public DutyPopupCoordinator(DutySettings settings, ILogger<DutyPopupCoordinator> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    /// <summary>显示值日卡片；新提醒会先关闭旧卡片。</summary>
    public void Show(DutyView view, string? message = null, string? title = null)
    {
        if (_stopped || !_settings.Enabled)
        {
            return;
        }

        try
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                ShowCore(view, message, title);
            }
            else
            {
                Dispatcher.UIThread.Post(() => ShowCore(view, message, title));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "调度值日弹窗失败。");
        }
    }

    /// <summary>关闭当前卡片；没有卡片时为空操作。</summary>
    public void Close()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                CloseCore();
            }
            else
            {
                Dispatcher.UIThread.Post(CloseCore);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "调度关闭值日弹窗失败。");
        }
    }

    private void ShowCore(DutyView view, string? message, string? title)
    {
        if (_stopped || !_settings.Enabled)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(view);
        CloseCore();

        var seconds = Math.Clamp(_settings.OverlayDurationSeconds, 3, 300);
        var window = new DutyPopupWindow(
            view,
            message,
            TimeSpan.FromSeconds(seconds),
            title,
            OnPopupClosed,
            _logger);
        _window = window;

        try
        {
            window.Show();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "显示值日弹窗失败。");
            window.Dismiss();
            if (ReferenceEquals(_window, window))
            {
                _window = null;
            }
        }
    }

    private void CloseCore()
    {
        var window = _window;
        _window = null;
        window?.Dismiss();
    }

    private void OnPopupClosed(DutyPopupWindow window)
    {
        if (ReferenceEquals(_window, window))
        {
            _window = null;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopped = true;
        if (Dispatcher.UIThread.CheckAccess())
        {
            CloseCore();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    CloseCore();
                    completion.SetResult();
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            });
        }
        catch (Exception ex)
        {
            completion.SetException(ex);
        }

        return completion.Task;
    }

    public void Dispose()
    {
        _stopped = true;
        Close();
    }
}
