using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private enum CaptureNoticeKind { Ready, Saved, Failed }

    private WindowsCaptureShortcut? _captureShortcut;
    private CancellationTokenSource? _captureLifetime;
    private DispatcherTimer? _captureTrackingTimer;
    private DispatcherTimer? _captureNoticeTimer;
    private Window? _captureNotice;
    private CaptureWindow? _captureForeground;
    private bool _captureInProgress;

    private void UpdateCaptureTracking()
    {
        var fixture = _captureVerificationPictures != null;
        if (_closed || _verification && !fixture || !WindowsGameCapture.IsAvailable ||
            !_library.Preferences.EnableLooseyOverlay || _sessions.Count == 0)
        {
            StopCaptureTracking();
            return;
        }
        if (_captureLifetime != null) return;

        if (!fixture)
        {
            try
            {
                _captureShortcut = new WindowsCaptureShortcut(capture => _ = CaptureScreenshot(capture));
            }
            catch (Win32Exception)
            {
                Status("Loosey Overlay could not enable the F12 shortcut.");
                return;
            }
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
        ShowCaptureNotice(window, CaptureNoticeKind.Ready);
    }

    private async Task CaptureScreenshot(CaptureWindow target)
    {
        if (_captureInProgress || _captureLifetime == null || !WindowsCaptureShortcut.IsForeground(target) ||
            _sessions.RunningGameId(target.ProcessId) is not { } gameId) return;

        var utc = DateTime.UtcNow;
        var cancellation = _captureLifetime.Token;
        var pictures = _captureVerificationPictures;
        _captureInProgress = true;
        try
        {
            await Task.Run(() =>
            {
                var folder = LooseyCaptureFiles.GetGameFolder(gameId, pictures);
                var image = WindowsGameCapture.Capture(target, () =>
                    WindowsCaptureShortcut.IsForeground(target) && _sessions.RunningGameId(target.ProcessId) == gameId, cancellation);
                LooseyCaptureFiles.SaveOriginal(folder, utc, image, cancellation);
            }, cancellation);
            if (cancellation.IsCancellationRequested) return;
            ReportCaptureSaved(target, cancellation);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or
            Win32Exception or NotSupportedException or InvalidOperationException or TimeoutException or ArgumentException or OverflowException)
        {
            if (cancellation.IsCancellationRequested) return;
            Status("Could not capture screenshot. " + error.Message);
            ShowCaptureResult(target, CaptureNoticeKind.Failed);
        }
        finally
        {
            _captureInProgress = false;
        }
    }

    private void ReportCaptureSaved(CaptureWindow target, CancellationToken cancellation)
    {
        Status("Screenshot saved to Pictures/Loosey Captures.");
        ShowCaptureResult(target, CaptureNoticeKind.Saved);
        if (_library.Preferences.DisableCaptureShutterSound) return;
        var shutter = Task.Run(() => !cancellation.IsCancellationRequested && WindowsCaptureSound.PlayShutter(), cancellation);
        if (_captureVerificationPictures != null) _captureVerificationShutter = shutter;
    }

    private void ShowCaptureResult(CaptureWindow target, CaptureNoticeKind kind)
    {
        if (!WindowsCaptureShortcut.IsForeground(target)) return;
        // An early capture can finish before the first foreground tick for this window.
        _captureForeground = target;
        ShowCaptureNotice(target, kind);
    }

    private void ShowCaptureNotice(CaptureWindow target, CaptureNoticeKind kind)
    {
        CloseCaptureNotice();
        var screen = Screens.ScreenFromPoint(target.Center);
        if (screen == null) return;
        const double panelWidth = 260, shadowMargin = 10, screenMargin = 16;
        var scale = EffectiveInterfaceScale;
        var visibleInset = (screenMargin - shadowMargin) * scale;
        var width = Math.Min((panelWidth + 2 * shadowMargin) * scale,
            screen.WorkingArea.Width / screen.Scaling - 2 * visibleInset);
        if (width <= 0) return;

        var panel = BuildCaptureNoticePanel(kind);
        var surface = new Border
        {
            Margin = new Thickness(shadowMargin),
            CornerRadius = (CornerRadius)this.FindResource("LG.PanelRadius")!,
            BoxShadow = (BoxShadows)this.FindResource("LG.SmallShadow")!,
            Child = panel
        };
        var layout = new LayoutTransformControl { LayoutTransform = new ScaleTransform(scale, scale), Child = surface };
        var animate = !_verification && !_library.Preferences.ReduceMotion && WindowsDesktop.AllowAnimations();
        var notice = new Window
        {
            Title = "Loosey Overlay",
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            WindowDecorations = WindowDecorations.None,
            RequestedThemeVariant = ActualThemeVariant,
            FontFamily = FontFamily,
            FontSize = FontSize,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Background = Brushes.Transparent,
            TransparencyBackgroundFallback = this.FindResource("LG.Canvas") as IBrush,
            Foreground = this.FindResource("LG.Text") as IBrush,
            Content = layout
        };
        // A separate top-level window doesn't inherit the launcher's window-local resources.
        foreach (var key in new[] { "LG.PanelRadius", "LG.Line", "LG.Text", "LG.Muted" })
            notice.Resources[key] = this.FindResource(key);
        var fill = (ISolidColorBrush)this.FindResource("LG.Surface")!;
        notice.Resources["LG.Surface"] = _library.Preferences.DisableTranslucency
            ? fill : new SolidColorBrush(fill.Color, .94);
        notice.Classes.Set("lg-opaque", _library.Preferences.DisableTranslucency);
        notice.Position = new PixelPoint(screen.WorkingArea.Right - (int)Math.Ceiling((width + visibleInset) * screen.Scaling),
            screen.WorkingArea.Y + (int)Math.Ceiling(visibleInset * screen.Scaling));
        Win32Properties.AddWndProcHookCallback(notice, PassCaptureNoticeInput);
        WindowsDesktop.SetWindowMotion(notice, !animate);
        _captureNotice = notice;
        notice.Show();
        if (notice.TryGetPlatformHandle()?.Handle is { } handle) EnableWindow(handle, false);
        if (animate)
        {
            var motion = new CancellationTokenSource();
            _viewMotion.Add(layout, motion);
            _ = RunMotion(layout, token => ViewMotion.Reveal(layout, fadeOnly: true, token), motion);
        }

        _captureNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _captureNoticeTimer.Tick += (_, _) => CloseCaptureNotice();
        _captureNoticeTimer.Start();
    }

    private Control BuildCaptureNoticePanel(CaptureNoticeKind kind)
    {
        if (kind == CaptureNoticeKind.Ready)
            return Section("Loosey Overlay", Label("Active · F12 to capture", muted: true));

        var saved = kind == CaptureNoticeKind.Saved;
        var label = Label(saved ? "Screenshot saved" : "Could not capture screenshot", muted: true);
        var icon = Symbol(saved ? "LG.Icon.Check" : "LG.Icon.Info", 14);
        icon.Foreground = this.FindResource(saved ? "LG.Accent" : "LG.Warning") as IBrush;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 7, Children = { icon, label } };
        Grid.SetColumn(label, 1);
        return Section("Loosey Overlay", row);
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
        if (_captureNotice?.Content is Control content) CancelMotion(content);
        _captureNotice?.Close();
        _captureNotice = null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enabled);
}
