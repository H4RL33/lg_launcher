using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;

namespace LGLauncher;

internal readonly record struct CaptureWindow(nint Handle, int ProcessId, PixelPoint Center);

internal sealed class WindowsCaptureShortcut : IDisposable
{
    private const int LowLevelKeyboard = 13;
    private const int F12 = 0x7b;
    private const int Injected = 0x10;
    private const int AltDown = 0x20;
    private const int KeyUp = 0x80;
    private readonly KeyboardHook _callback;
    private readonly Action<CaptureWindow> _capture;
    private nint _hook;
    private bool _pressed;

    internal WindowsCaptureShortcut(Action<CaptureWindow> capture)
    {
        _capture = capture;
        _callback = HandleKeyboard;
        _hook = SetWindowsHookEx(LowLevelKeyboard, _callback, GetModuleHandle(null), 0);
        if (_hook == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    private nint HandleKeyboard(int code, nint message, nint data)
    {
        // The callback never intercepts or stores keys. An F12 edge schedules validation on the UI thread.
        if (code == 0 && Marshal.ReadInt32(data) == F12)
        {
            var flags = Marshal.ReadInt32(data, 8);
            if ((flags & Injected) == 0)
            {
                if ((flags & KeyUp) != 0) _pressed = false;
                else if (!_pressed)
                {
                    _pressed = true;
                    if ((flags & AltDown) == 0 && ForegroundWindow() is { } target)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_hook != 0) _capture(target);
                        });
                    }
                }
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    internal static CaptureWindow? ForegroundWindow()
    {
        var window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var processId) == 0 || processId == 0 ||
            !GetWindowRect(window, out var rect)) return null;

        var center = new PixelPoint(rect.Left + (rect.Right - rect.Left) / 2, rect.Top + (rect.Bottom - rect.Top) / 2);
        return new CaptureWindow(window, processId, center);
    }

    internal static bool IsForeground(CaptureWindow target) =>
        GetForegroundWindow() == target.Handle &&
        GetWindowThreadProcessId(target.Handle, out var processId) != 0 && processId == target.ProcessId;

    public void Dispose()
    {
        if (_hook == 0) return;
        UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate nint KeyboardHook(int code, nint message, nint data);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandle(string? module);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", ExactSpelling = true, SetLastError = true)]
    private static extern nint SetWindowsHookEx(int id, KeyboardHook callback, nint module, uint thread);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);
}
