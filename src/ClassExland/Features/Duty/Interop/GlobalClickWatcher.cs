// Adapted from ClassIsland.DutyRoster (https://github.com/Gordonynh/DutyRoster).
// Copyright (c) 2026 GordonYoung. Licensed under the MIT License.
// The full license notice is in Features/Duty/ThirdPartyNotices/DutyRoster.txt.

using System.Runtime.InteropServices;

namespace ClassExland.Features.Duty.Interop;

/// <summary>
/// 在弹窗显示期间监听鼠标按下，实现点击弹窗外任意位置关闭。
/// 钩子只安装到弹窗关闭，且始终把消息放行给原目标窗口。
/// </summary>
internal sealed class GlobalClickWatcher : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const int WmMButtonDown = 0x0207;
    private const int WmXButtonDown = 0x020B;

    private readonly Action _onClick;

    // 非托管层不持有托管委托引用，必须由本对象保留，避免委托被 GC 回收。
    private readonly LowLevelMouseProc _proc;

    private IntPtr _hook;
    private IntPtr _windowHandle;
    private volatile bool _disposed;

    public GlobalClickWatcher(Action onClick)
    {
        _onClick = onClick;
        _proc = HookCallback;
    }

    /// <summary>
    /// 安装低级鼠标钩子。返回 false 时调用方应继续使用窗口自身点击和自动关闭。
    /// </summary>
    public bool Start(IntPtr windowHandle)
    {
        if (!OperatingSystem.IsWindows() || _disposed || _hook != IntPtr.Zero)
        {
            return !_disposed && _hook != IntPtr.Zero;
        }

        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        _windowHandle = windowHandle;
        try
        {
            _hook = SetWindowsHookEx(WhMouseLl, _proc, IntPtr.Zero, 0);
            return _hook != IntPtr.Zero;
        }
        catch (Exception)
        {
            _hook = IntPtr.Zero;
            _windowHandle = IntPtr.Zero;
            return false;
        }
    }

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        var hook = Volatile.Read(ref _hook);
        if (code >= 0 && !_disposed && hook != IntPtr.Zero)
        {
            var message = (int)wParam;
            if (message is WmLButtonDown or WmRButtonDown or WmMButtonDown or WmXButtonDown)
            {
                try
                {
                    var mouse = Marshal.PtrToStructure<MouseHookStruct>(lParam);
                    if (!IsInsideWindow(mouse.Point.X, mouse.Point.Y))
                    {
                        // 弹窗自身的点击由 Avalonia 指针事件处理，才能区分点击与拖动。
                        _onClick();
                    }
                }
                catch (Exception)
                {
                    // 低级钩子回调中的异常绝不能穿过非托管边界。
                }
            }
        }

        return CallNextHookEx(hook, code, wParam, lParam);
    }

    private bool IsInsideWindow(int x, int y)
    {
        if (_windowHandle == IntPtr.Zero || !GetWindowRect(_windowHandle, out var rect))
        {
            return false;
        }

        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var hook = Interlocked.Exchange(ref _hook, IntPtr.Zero);
        _windowHandle = IntPtr.Zero;
        if (hook == IntPtr.Zero)
        {
            return;
        }

        try
        {
            UnhookWindowsHookEx(hook);
        }
        catch (Exception)
        {
            // 卸载失败不向 UI 抛出；进程退出时系统仍会回收钩子。
        }
    }

    private delegate IntPtr LowLevelMouseProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookStruct
    {
        public NativePoint Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
}
