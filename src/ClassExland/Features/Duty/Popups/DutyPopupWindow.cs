// Adapted from ClassIsland.DutyRoster (https://github.com/Gordonynh/DutyRoster).
// Copyright (c) 2026 GordonYoung. Licensed under the MIT License.
// The full license notice is in Features/Duty/ThirdPartyNotices/DutyRoster.txt.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ClassExland.Contracts;
using ClassExland.Features.Duty.Interop;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Duty.Popups;

/// <summary>
/// 独立的透明值日卡片窗口。人名是视觉主体，项目名次要；不铺满屏幕。
/// </summary>
internal sealed class DutyPopupWindow : Window
{
    private const double PreferredWidth = 560;
    private const double DragThresholdPixelsSquared = 4 * 4;
    private const double ScreenMarginDips = 24;

    private readonly Border _card;
    private readonly DispatcherTimer _autoClose;
    private readonly Action<DutyPopupWindow> _onClosed;
    private readonly ILogger _logger;

    private TopmostEnforcer? _topmost;
    private GlobalClickWatcher? _clickWatcher;
    private IPointer? _capturedPointer;

    private bool _pointerDown;
    private bool _dragging;
    private bool _hasDragged;
    private bool _closing;
    private bool _resourcesCleaned;
    private bool _closeNotified;

    private PixelPoint _pressOrigin;
    private PixelPoint _grabOffset;

    public DutyPopupWindow(
        DutyView view,
        string? message,
        TimeSpan autoCloseAfter,
        string? title,
        Action<DutyPopupWindow> onClosed,
        ILogger logger)
    {
        _onClosed = onClosed;
        _logger = logger;

        SystemDecorations = SystemDecorations.None;
        Background = null;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Height;

        var primary = Screens.Primary;
        Width = primary is null ? PreferredWidth : GetFittingWidth(primary);
        _card = BuildCard(view, message, title);
        if (primary is not null)
        {
            _card.MaxHeight = GetFittingMaxHeight(primary);
        }

        Content = new Panel { Children = { _card } };

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += OnPointerCaptureLost;
        SizeChanged += OnSizeChanged;
        ScalingChanged += OnScalingChanged;
        Screens.Changed += OnScreensChanged;

        _autoClose = new DispatcherTimer
        {
            Interval = autoCloseAfter < TimeSpan.FromSeconds(3)
                ? TimeSpan.FromSeconds(3)
                : autoCloseAfter > TimeSpan.FromMinutes(5)
                    ? TimeSpan.FromMinutes(5)
                    : autoCloseAfter
        };
        _autoClose.Tick += (_, _) => Dismiss();
    }

    private static Border BuildCard(DutyView view, string? message, string? title)
    {
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? "值日提醒" : title.Trim();
        var accent = FindAccent(view);
        var primaryText = Color.FromArgb(255, 247, 249, 255);
        var secondaryText = Color.FromArgb(175, 185, 201, 222);
        var divider = Color.FromArgb(65, 255, 255, 255);

        var badge = new Border
        {
            Background = new SolidColorBrush(accent, 0.18),
            BorderBrush = new SolidColorBrush(accent, 0.55),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 4),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(view.SlotLabel)
                    ? "值日"
                    : $"值日 · {view.SlotLabel}",
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(primaryText)
            }
        };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                badge,
                new TextBlock
                {
                    Text = view.Date.ToString("M月d日", CultureInfo.InvariantCulture),
                    FontSize = 13,
                    Foreground = new SolidColorBrush(secondaryText),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                }
            }
        };
        Grid.SetColumn(header.Children[1], 1);

        var itemsHost = new StackPanel { Spacing = 14 };
        if (view.Items.Count == 0)
        {
            itemsHost.Children.Add(new TextBlock
            {
                Text = "今日暂无值日安排",
                FontSize = 28,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(primaryText),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            foreach (var item in view.Items)
            {
                if (itemsHost.Children.Count > 0)
                {
                    itemsHost.Children.Add(new Rectangle
                    {
                        Height = 1,
                        Fill = new SolidColorBrush(divider)
                    });
                }

                var names = new TextBlock
                {
                    Inlines = new InlineCollection(),
                    FontSize = 32,
                    FontWeight = FontWeight.Bold,
                    Foreground = new SolidColorBrush(primaryText),
                    TextWrapping = TextWrapping.Wrap
                };

                if (item.Persons.Count == 0)
                {
                    names.Inlines.Add(new Run
                    {
                        Text = "未安排",
                        Foreground = new SolidColorBrush(secondaryText)
                    });
                }
                else
                {
                    for (var i = 0; i < item.Persons.Count; i++)
                    {
                        if (i > 0)
                        {
                            names.Inlines.Add(new Run
                            {
                                Text = "  ·  ",
                                FontSize = 20,
                                FontWeight = FontWeight.Normal,
                                Foreground = new SolidColorBrush(secondaryText)
                            });
                        }

                        var person = item.Persons[i];
                        var color = TryParseColor(person.Color ?? item.Color, out var parsed)
                            ? parsed
                            : primaryText;
                        names.Inlines.Add(new Run
                        {
                            Text = string.IsNullOrWhiteSpace(person.Name) ? "未命名" : person.Name,
                            Foreground = new SolidColorBrush(color)
                        });
                    }
                }

                itemsHost.Children.Add(new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(item.Project) ? "值日项目" : item.Project,
                            FontSize = 14,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = new SolidColorBrush(secondaryText),
                            TextWrapping = TextWrapping.Wrap
                        },
                        names
                    }
                });
            }
        }

        var scroller = new ScrollViewer
        {
            Content = itemsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new TextBlock
                {
                    Text = "点击任意处关闭 · 拖动移动",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromArgb(135, 185, 201, 222))
                },
                new TextBlock
                {
                    Text = resolvedTitle,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromArgb(110, 185, 201, 222))
                }
            }
        };
        Grid.SetColumn(footer.Children[1], 1);

        var content = new StackPanel
        {
            Spacing = 16,
            Children = { header, scroller, footer }
        };
        if (!string.IsNullOrWhiteSpace(message))
        {
            content.Children.Insert(1, new TextBlock
            {
                Text = message,
                FontSize = 14,
                Foreground = new SolidColorBrush(secondaryText),
                TextWrapping = TextWrapping.Wrap
            });
        }

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(246, 18, 24, 36)),
            BorderBrush = new SolidColorBrush(accent, 0.78),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(24, 20, 24, 16),
            Child = content
        };
    }

    private static Color FindAccent(DutyView view)
    {
        foreach (var item in view.Items)
        {
            if (TryParseColor(item.Color, out var itemColor))
            {
                return itemColor;
            }

            foreach (var person in item.Persons)
            {
                if (TryParseColor(person.Color, out var personColor))
                {
                    return personColor;
                }
            }
        }

        return Color.Parse("#6C9CFF");
    }

    private static bool TryParseColor(string? value, out Color color)
    {
        color = default;
        return !string.IsNullOrWhiteSpace(value) && Color.TryParse(value, out color);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        try
        {
            FitAndClamp(false);
            PlaceBottomRight();

            _topmost = new TopmostEnforcer(this, TimeSpan.FromMilliseconds(600));
            _topmost.Attach();

            _clickWatcher = new GlobalClickWatcher(() => Dispatcher.UIThread.Post(Dismiss));
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (!_clickWatcher.Start(handle))
            {
                // 钩子不可用时保留窗口自身点击 + 自动关闭，不影响提醒功能。
                _clickWatcher.Dispose();
                _clickWatcher = null;
                if (OperatingSystem.IsWindows())
                {
                    _logger.LogWarning("全局点击监听不可用，值日弹窗将使用窗口自身点击和自动关闭。");
                }
            }

            _autoClose.Start();
            Dispatcher.UIThread.Post(PlaceAfterLayout);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "初始化值日弹窗失败。");
            Dismiss();
        }
    }

    private void PlaceAfterLayout()
    {
        if (_closing || _resourcesCleaned)
        {
            return;
        }

        try
        {
            FitAndClamp(false);
            if (_hasDragged)
            {
                ClampToScreen(GetScreen(true));
            }
            else
            {
                PlaceBottomRight();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "校正值日弹窗位置失败。");
        }
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!_closing && !_resourcesCleaned)
        {
            FitAndClamp(false);
        }
    }

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        if (!_closing && !_resourcesCleaned)
        {
            FitAndClamp(false);
        }
    }

    private void OnScreensChanged(object? sender, EventArgs e)
    {
        if (!_closing && !_resourcesCleaned)
        {
            FitAndClamp(false);
        }
    }

    private void FitAndClamp(bool preferPositionScreen)
    {
        var screen = GetScreen(preferPositionScreen);
        if (screen is null)
        {
            return;
        }

        var scale = GetScale(screen);
        var area = GetUsableArea(screen);
        var margin = (int)Math.Round(ScreenMarginDips * scale);
        var fittingWidth = GetFittingWidth(screen);
        var fittingHeight = GetFittingMaxHeight(screen);

        if (Math.Abs(Width - fittingWidth) > 0.01)
        {
            Width = fittingWidth;
        }

        if (Math.Abs(_card.MaxHeight - fittingHeight) > 0.01)
        {
            _card.MaxHeight = fittingHeight;
        }

        ClampToScreen(screen);
    }

    private void PlaceBottomRight()
    {
        var screen = GetScreen(false);
        if (screen is null)
        {
            return;
        }

        var area = GetUsableArea(screen);
        var scale = GetScale(screen);
        var margin = (int)Math.Round(ScreenMarginDips * scale);
        var width = (int)Math.Ceiling(Bounds.Width * scale);
        var height = (int)Math.Ceiling(Bounds.Height * scale);
        Position = new PixelPoint(
            area.X + Math.Max(0, area.Width - width - margin),
            area.Y + Math.Max(0, area.Height - height - margin));
        ClampToScreen(screen);
    }

    private void ClampToScreen(Screen? screen)
    {
        if (screen is null || _closing)
        {
            return;
        }

        var area = GetUsableArea(screen);
        var scale = GetScale(screen);
        var width = (int)Math.Ceiling(Bounds.Width * scale);
        var height = (int)Math.Ceiling(Bounds.Height * scale);
        Position = new PixelPoint(
            Math.Clamp(Position.X, area.X, Math.Max(area.X, area.X + area.Width - width)),
            Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - height)));
    }

    private Screen? GetScreen(bool preferPosition)
    {
        try
        {
            if (preferPosition)
            {
                return Screens.ScreenFromPoint(Position)
                       ?? Screens.ScreenFromWindow(this)
                       ?? Screens.Primary;
            }

            return Screens.ScreenFromWindow(this)
                   ?? Screens.ScreenFromPoint(Position)
                   ?? Screens.Primary;
        }
        catch (ObjectDisposedException)
        {
            return Screens.Primary;
        }
    }

    private static PixelRect GetUsableArea(Screen screen)
    {
        var workingArea = screen.WorkingArea;
        return workingArea.Width > 0 && workingArea.Height > 0
            ? workingArea
            : screen.Bounds;
    }

    private static double GetScale(Screen screen)
    {
        return screen.Scaling > 0 ? screen.Scaling : 1;
    }

    private static double GetFittingWidth(Screen screen)
    {
        var scale = GetScale(screen);
        var area = GetUsableArea(screen);
        var margin = (int)Math.Round(ScreenMarginDips * scale);
        var available = Math.Max(1, area.Width - margin * 2);
        return Math.Min(PreferredWidth, available / scale);
    }

    private static double GetFittingMaxHeight(Screen screen)
    {
        var scale = GetScale(screen);
        var area = GetUsableArea(screen);
        var margin = (int)Math.Round(ScreenMarginDips * scale);
        var available = Math.Max(1, area.Height - margin * 2);
        return available / scale;
    }

    private PixelPoint ToScreenPoint(Point point)
    {
        return ((Avalonia.Rendering.IRenderRoot)this).PointToScreen(point);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_closing)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            if (point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed)
            {
                Dismiss();
            }

            return;
        }

        _pointerDown = true;
        _dragging = false;
        _pressOrigin = ToScreenPoint(point.Position);
        _grabOffset = new PixelPoint(
            _pressOrigin.X - Position.X,
            _pressOrigin.Y - Position.Y);
        _capturedPointer = e.Pointer;
        e.Pointer.Capture(this);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_pointerDown || _closing)
        {
            return;
        }

        var current = ToScreenPoint(e.GetPosition(this));
        var dx = current.X - _pressOrigin.X;
        var dy = current.Y - _pressOrigin.Y;
        if (!_dragging && dx * dx + dy * dy <= DragThresholdPixelsSquared)
        {
            return;
        }

        _dragging = true;
        _hasDragged = true;
        Position = new PixelPoint(current.X - _grabOffset.X, current.Y - _grabOffset.Y);
        FitAndClamp(true);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var wasPointerDown = _pointerDown;
        var wasDragging = _dragging;
        _pointerDown = false;
        _dragging = false;
        ReleaseCapture();

        // 超过 4 物理像素的拖动不视为点击，避免挪窗口时误关。
        if (wasPointerDown && !wasDragging)
        {
            Dismiss();
        }
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _pointerDown = false;
        _dragging = false;
        _capturedPointer = null;
    }

    private void ReleaseCapture()
    {
        var pointer = _capturedPointer;
        _capturedPointer = null;
        if (pointer is null)
        {
            return;
        }

        try
        {
            pointer.Capture(null);
        }
        catch (Exception)
        {
            // 捕获已由系统释放时无需额外处理。
        }
    }

    /// <summary>关闭当前弹窗；重复调用安全。</summary>
    public void Dismiss()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        _autoClose.Stop();
        _clickWatcher?.Dispose();
        _clickWatcher = null;
        ReleaseCapture();

        try
        {
            Close();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "关闭值日弹窗时出现异常。");
            NotifyClosed();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 在原生窗口销毁前卸载钩子、计时器并恢复窗口扩展样式。
        CleanupResources();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CleanupResources();
        base.OnClosed(e);
        NotifyClosed();
    }

    private void CleanupResources()
    {
        if (_resourcesCleaned)
        {
            return;
        }

        _resourcesCleaned = true;
        _autoClose.Stop();
        _clickWatcher?.Dispose();
        _clickWatcher = null;
        _topmost?.Dispose();
        _topmost = null;
        ReleaseCapture();

        Screens.Changed -= OnScreensChanged;
        ScalingChanged -= OnScalingChanged;
        SizeChanged -= OnSizeChanged;
        PointerCaptureLost -= OnPointerCaptureLost;
    }

    private void NotifyClosed()
    {
        if (_closeNotified)
        {
            return;
        }

        _closeNotified = true;
        CleanupResources();
        _onClosed(this);
    }
}
