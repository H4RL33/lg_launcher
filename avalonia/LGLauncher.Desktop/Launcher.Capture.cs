using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private WindowsCaptureShortcut? _captureShortcut;
    private CancellationTokenSource? _captureLifetime;
    private DispatcherTimer? _captureTrackingTimer;
    private DispatcherTimer? _captureNoticeTimer;
    private Window? _captureNotice;
    private CaptureWindow? _captureForeground;
    private bool _captureInProgress;

    private void UpdateCaptureTracking()
    {
        if (_closed || _verification || !WindowsGameCapture.IsAvailable ||
            !_library.Preferences.EnableLooseyOverlay || _sessions.Count == 0)
        {
            StopCaptureTracking();
            return;
        }
        if (_captureShortcut != null) return;

        try
        {
            _captureShortcut = new WindowsCaptureShortcut(capture => _ = CaptureScreenshot(capture));
        }
        catch (Win32Exception)
        {
            Status("Loosey Overlay could not enable the F12 shortcut.");
            return;
        }
        _captureLifetime = new CancellationTokenSource();
        _captureTrackingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _captureTrackingTimer.Tick += (_, _) => CheckCaptureForeground();
        _captureTrackingTimer.Start();
    }

    private void StopCaptureTracking()
    {
        _captureShortcut?.Dispose();
        _captureShortcut = null;
        _captureLifetime?.Cancel();
        _captureLifetime?.Dispose();
        _captureLifetime = null;
        _captureTrackingTimer?.Stop();
        _captureTrackingTimer = null;
        _captureForeground = null;
        CloseCaptureNotice();
    }

    private void CheckCaptureForeground()
    {
        var target = WindowsCaptureShortcut.ForegroundWindow();
        if (target is not { } window || _sessions.RunningGameId(window.ProcessId) == null)
        {
            _captureForeground = null;
            CloseCaptureNotice();
            return;
        }
        if (_captureForeground is { } previous && previous.Handle == window.Handle && previous.ProcessId == window.ProcessId) return;
        _captureForeground = window;
        ShowCaptureNotice(window, "Active · F12 to capture");
    }

    private async Task CaptureScreenshot(CaptureWindow target)
    {
        if (_captureInProgress || _captureLifetime == null || !WindowsCaptureShortcut.IsForeground(target) ||
            _sessions.RunningGameId(target.ProcessId) is not { } gameId) return;

        var utc = DateTime.UtcNow;
        var cancellation = _captureLifetime.Token;
        _captureInProgress = true;
        try
        {
            await Task.Run(() =>
            {
                var folder = LooseyCaptureFiles.GetGameFolder(gameId);
                var image = WindowsGameCapture.Capture(target, () =>
                    WindowsCaptureShortcut.IsForeground(target) && _sessions.RunningGameId(target.ProcessId) == gameId, cancellation);
                LooseyCaptureFiles.SaveOriginal(folder, utc, image, cancellation);
            }, cancellation);
            if (cancellation.IsCancellationRequested) return;
            Status("Screenshot saved to Pictures/Loosey Captures.");
            if (WindowsCaptureShortcut.IsForeground(target)) ShowCaptureNotice(target, "Screenshot saved");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or
            Win32Exception or NotSupportedException or InvalidOperationException or TimeoutException or ArgumentException or OverflowException)
        {
            if (cancellation.IsCancellationRequested) return;
            Status("Could not capture screenshot. " + error.Message);
            if (WindowsCaptureShortcut.IsForeground(target)) ShowCaptureNotice(target, "Could not capture screenshot");
        }
        finally
        {
            _captureInProgress = false;
        }
    }

    private void ShowCaptureNotice(CaptureWindow target, string detail)
    {
        CloseCaptureNotice();
        var screen = Screens.ScreenFromPoint(target.Center);
        if (screen == null) return;
        var notice = new Window
        {
            Title = "Loosey Overlay",
            Width = 260,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            WindowDecorations = WindowDecorations.None,
            Background = this.FindResource("LG.Canvas") as IBrush,
            Foreground = this.FindResource("LG.Text") as IBrush,
            Content = Section("Loosey Overlay", Label(detail, muted: true))
        };
        notice.Position = new PixelPoint(screen.WorkingArea.Right - (int)Math.Ceiling(276 * screen.Scaling),
            screen.WorkingArea.Y + (int)Math.Ceiling(16 * screen.Scaling));
        Win32Properties.AddWndProcHookCallback(notice, PassCaptureNoticeInput);
        _captureNotice = notice;
        notice.Show();
        if (notice.TryGetPlatformHandle()?.Handle is { } handle) EnableWindow(handle, false);

        _captureNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _captureNoticeTimer.Tick += (_, _) => CloseCaptureNotice();
        _captureNoticeTimer.Start();
    }

    private static nint PassCaptureNoticeInput(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        const uint hitTest = 0x0084, mouseActivate = 0x0021;
        if (message == hitTest)
        {
            handled = true;
            return -1; // HTTRANSPARENT
        }
        if (message == mouseActivate)
        {
            handled = true;
            return 3; // MA_NOACTIVATE
        }
        return 0;
    }

    private void CloseCaptureNotice()
    {
        _captureNoticeTimer?.Stop();
        _captureNoticeTimer = null;
        _captureNotice?.Close();
        _captureNotice = null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enabled);
}
