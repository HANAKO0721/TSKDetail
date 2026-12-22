using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TSKDetail.Desktop;

internal sealed class OverlayInput : IDisposable
{
    private const int HotkeyId = 0x5444;
    private const int ExtendedStyle = -20;
    private const long Transparent = 0x20;
    private const long NoActivate = 0x08000000;
    private readonly Window _window;
    private readonly Action _toggle;
    private readonly HwndSource _source;
    private readonly nint _handle;
    private readonly bool _registered;
    private nint _previousForeground;

    internal OverlayInput(Window window, Action toggle)
    {
        _window = window;
        _toggle = toggle;
        _handle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_handle);
        _source.AddHook(WindowMessage);
        _registered = RegisterHotKey(_handle, HotkeyId, 0x0001 | 0x0002 | 0x4000, 0x44);
        RegistrationError = _registered ? 0 : Marshal.GetLastWin32Error();
    }

    internal bool HasHotkey => _registered;
    internal int RegistrationError { get; }

    internal void SetInteractive(bool enabled)
    {
        // Modify this overlay only. Layered-window hit testing and NOACTIVATE:
        // https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles
        if (enabled && GetForegroundWindow() != _handle) _previousForeground = GetForegroundWindow();
        long style = GetWindowLongPtrW(_handle, ExtendedStyle).ToInt64();
        style = enabled ? style & ~(Transparent | NoActivate) : style | Transparent | NoActivate;
        SetWindowLongPtrW(_handle, ExtendedStyle, (nint)style);
        SetWindowPos(_handle, 0, 0, 0, 0, 0, 0x0037);
        if (enabled && _window.IsVisible) _window.Activate();
        else if (!enabled && GetForegroundWindow() == _handle && _previousForeground != 0 && IsWindow(_previousForeground)) SetForegroundWindow(_previousForeground);
    }

    internal static void PositionControls(Window controls, Point topLeft, Point bottomRight)
    {
        nint handle = new WindowInteropHelper(controls).Handle;
        if (handle == 0) return;
        int left = (int)Math.Round(topLeft.X);
        int top = (int)Math.Round(topLeft.Y);
        int width = (int)Math.Round(bottomRight.X) - left;
        int height = (int)Math.Round(bottomRight.Y) - top;
        const uint keepActivationAndZOrder = 0x0010 | 0x0004 | 0x0200;
        SetWindowPos(handle, 0, left, top, width, height, keepActivationAndZOrder);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == HotkeyId)
        {
            _toggle();
            handled = true;
        }
        return 0;
    }

    public void Dispose()
    {
        if (_registered) UnregisterHotKey(_handle, HotkeyId);
        _source.RemoveHook(WindowMessage);
    }
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
}

