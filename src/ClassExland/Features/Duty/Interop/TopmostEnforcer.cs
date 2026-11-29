// Adapted from ClassIsland.DutyRoster (https://github.com/Gordonynh/DutyRoster).
// Copyright (c) 2026 GordonYoung. Licensed under the MIT License.
// The full license notice is in Features/Duty/ThirdPartyNotices/DutyRoster.txt.

using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ClassExland.Features.Duty.Interop;

/// <summary>
/// 为普通卡片弹窗补充 Windows 置顶与不激活样式，并定期重申置顶。
/// 不参与整屏模式，也不会让其他窗口主动让位。
/// </summary>
internal sealed class TopmostEnforcer : IDisposable
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int ManagedStyleMask = WsExToolWindow | WsExNoActivate;

    private static readonly IntPtr HwndTopmost = new(-1);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private readonly Window _window;
    private readonly DispatcherTimer _timer;

    private IntPtr _handle;
    private int _originalExStyle;
    private bool _disposed;

    public TopmostEnforcer(Window window, TimeSpan? interval = null)
    {
        _window = window;
        var actualInterval = interval ?? TimeSpan.FromMilliseconds(600);
        if (actualInterval < TimeSpan.FromMilliseconds(200))
        {
            actualInterval = TimeSpan.FromMilliseconds(200);
        }

        _timer = new DispatcherTimer { Interval = actualInterval };
        _timer.Tick += (_, _) => Reassert();
    }

    /// <summary>窗口已显示后调用，以便取得原生句柄。</summary>
    public void Attach()
    {
        if (!OperatingSystem.IsWindows() || _disposed || _handle != IntPtr.Zero)
        {
            return;
        }

        _handle = _window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _originalExStyle = GetWindowLong(_handle, GwlExStyle);
            SetWindowLong(_handle, GwlExStyle, _originalExStyle | ManagedStyleMask);
        }
        catch (Exception)
        {
            // 扩展样式设置失败时，Avalonia 的 Topmost/ShowActivated 仍然有效。
        }

        Reassert();
        _timer.Start();
    }

    /// <summary>不改变位置和大小，也不激活窗口地把窗口顶回最上层。</summary>
    public void Reassert()
    {
        if (!OperatingSystem.IsWindows() || _disposed || _handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            SetWindowPos(_handle, HwndTopmost, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }
        catch (Exception)
        {
            // 单次失败无需打扰用户，下一个计时周期会再次尝试。
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        var handle = _handle;
        _handle = IntPtr.Zero;
        if (!OperatingSystem.IsWindows() || handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            // 只恢复本类添加的两个位，避免覆盖窗口生命周期内其他模块设置的样式。
            var current = GetWindowLong(handle, GwlExStyle);
            var restored = (current & ~ManagedStyleMask) | (_originalExStyle & ManagedStyleMask);
            SetWindowLong(handle, GwlExStyle, restored);
        }
        catch (Exception)
        {
            // 窗口可能已经销毁；忽略清理阶段的句柄错误。
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);
}
