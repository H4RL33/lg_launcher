using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LGLauncher;

internal sealed class WindowsNotifications : IDisposable
{
    private const uint NotificationMessage = 0x8A10;
    private const uint AddIcon = 0, ModifyIcon = 1, DeleteIcon = 2;
    private const uint MessageFlag = 1, IconFlag = 2, TipFlag = 4, InfoFlag = 16;
    private const long BalloonHide = 0x0403, BalloonTimeout = 0x0404, BalloonClick = 0x0405;
    private readonly Queue<(string Title, string Detail, Action Activate, Func<bool>? CanShow)> _pending = new();
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromSeconds(35) };
    private readonly Window _window;
    private NotifyIcon _current;
    private Action? _activate;
    private Func<bool>? _currentCanShow;
    private uint _nextId;
    private bool _disposed;

    internal WindowsNotifications(Window window)
    {
        _window = window;
        Win32Properties.AddWndProcHookCallback(window, HandleMessage);
        window.Opened += (_, _) => { if (_activate == null) ShowNext(); };
        _expiry.Tick += (_, _) => CloseCurrent(activate: false);
    }

    internal void Notify(string title, string detail, Action activate, Func<bool>? canShow = null)
    {
        if (_disposed) return;
        if (_pending.Count == 8) _pending.Dequeue();
        _pending.Enqueue((title, detail, activate, canShow));
        if (_activate == null) ShowNext();
    }

    internal void RefreshVisibility()
    {
        if (_currentCanShow?.Invoke() == false) CloseCurrent(activate: false);
    }

    internal async Task VerifyShellDelivery(Action activate)
    {
        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Notify("Loosey Launcher fixture", "Windows notification verification", () =>
        {
            activate();
            clicked.TrySetResult();
        });
        if (_activate == null) throw new InvalidOperationException("The Windows shell did not accept the fixture notification.");
        SendMessage(_current.Window, NotificationMessage, (nint)_current.Id, (nint)BalloonClick);
        await clicked.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    private void ShowNext()
    {
        if (_disposed || _window.TryGetPlatformHandle()?.Handle is not { } handle) return;
        while (_pending.TryDequeue(out var notice))
        {
            if (notice.CanShow?.Invoke() == false) continue;
            var icon = SendMessage(handle, 0x007F, (nint)2, 0); // WM_GETICON, ICON_SMALL2
            if (icon == 0) icon = LoadIcon(0, (nint)32512);
            var item = new NotifyIcon
            {
                Size = (uint)Marshal.SizeOf<NotifyIcon>(),
                Window = handle,
                Id = ++_nextId,
                Flags = MessageFlag | IconFlag | TipFlag,
                Callback = NotificationMessage,
                Icon = icon,
                Tip = "Loosey Launcher",
                Info = "",
                Title = ""
            };
            if (!ShellNotifyIcon(AddIcon, ref item)) continue;
            item.Flags = InfoFlag;
            item.Info = Limit(notice.Detail, 255);
            item.Title = Limit(notice.Title, 63);
            item.InfoFlags = 0x1 | 0x10 | 0x80; // Information, respect quiet time, suppress sound.
            _current = item;
            _activate = notice.Activate;
            _currentCanShow = notice.CanShow;
            if (ShellNotifyIcon(ModifyIcon, ref item))
            {
                _expiry.Start();
                return;
            }
            ShellNotifyIcon(DeleteIcon, ref _current);
            _activate = null;
            _currentCanShow = null;
        }
    }

    private static string Limit(string text, int length) =>
        text.Length <= length ? text : text[..(length - (Char.IsHighSurrogate(text[length - 1]) ? 1 : 0))];

    private nint HandleMessage(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != NotificationMessage || (uint)wParam != _current.Id || _activate == null) return 0;
        handled = true;
        var action = lParam.ToInt64();
        if (action is BalloonClick or BalloonHide or BalloonTimeout)
        {
            // Explorer can send callbacks while handling an icon operation.
            var id = _current.Id;
            Dispatcher.UIThread.Post(() =>
            {
                if (_activate != null && _current.Id == id) CloseCurrent(action == BalloonClick);
            });
        }
        return 0;
    }

    private void CloseCurrent(bool activate)
    {
        _expiry.Stop();
        var action = _activate;
        var allowed = _currentCanShow?.Invoke() != false;
        _activate = null;
        _currentCanShow = null;
        if (action != null) ShellNotifyIcon(DeleteIcon, ref _current);
        if (activate && allowed) action?.Invoke();
        ShowNext();
    }

    public void Dispose()
    {
        _disposed = true;
        _pending.Clear();
        CloseCurrent(activate: false);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIcon
    {
        internal uint Size;
        internal nint Window;
        internal uint Id;
        internal uint Flags;
        internal uint Callback;
        internal nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Tip;
        internal uint State;
        internal uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Info;
        internal uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string Title;
        internal uint InfoFlags;
        internal Guid Guid;
        internal nint BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint action, ref NotifyIcon data);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "LoadIconW")]
    private static extern nint LoadIcon(nint instance, nint iconName);
}
