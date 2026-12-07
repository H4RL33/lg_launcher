using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private string? _captureVerificationPictures;
    private Task<bool>? _captureVerificationShutter;

    internal async Task VerifyCapture(string reportPath)
    {
        Require(WindowsGameCapture.IsAvailable, "The capture fixture requires Windows Graphics Capture.");
        Require(_library.Games.Count == 0, "The capture fixture requires a fresh, disposable library.");
        var run = Path.GetDirectoryName(reportPath)!;
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The launcher executable is unavailable.");
        Require(!Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase),
            "Run the capture smoke with the built Windows executable.");

        var results = new List<string>();
        var closeGame = Path.Combine(run, "close-fixture-game");
        _captureVerificationPictures = Directory.CreateDirectory(Path.Combine(run, "Pictures")).FullName;
        var game = new Game
        {
            Id = "capture-fixture-game",
            Title = CaptureFixtureGame.Title,
            Path = executable,
            Arguments = FormattableString.Invariant($"--verify-capture-game {Environment.ProcessId} \"{closeGame}\"")
        };
        var originals = LooseyCaptureFiles.GetGameFolder(game.Id, _captureVerificationPictures);
        Require(!Directory.Exists(originals), "The fixture Pictures directory already contains captures.");

        _library.Games.Add(game);
        _library.Preferences.DisableContributionReminders = true;
        _library.Preferences.DisableSocialTools = true;
        Require(Save(), "The isolated fixture game could not be saved.");
        Activate();
        Navigate(Page.Behaviour);
        await WaitFor(() => CaptureSwitch("Capture screenshots") != null, "App Behaviour did not open.");
        var captureSwitch = CaptureSwitch("Capture screenshots")!;
        var shutterSwitch = CaptureSwitch("Shutter sound")!;
        Require(captureSwitch.IsChecked == false && !shutterSwitch.IsEffectivelyEnabled, "The fixture must start with capture off.");
        captureSwitch.FindAncestorOfType<HeaderedContentControl>()?.BringIntoView();
        await Task.Delay(120);
        Capture(Proof("01-app-behaviour-disabled.png"));
        captureSwitch.IsChecked = true;
        Require(_store.Load().Preferences.EnableLooseyOverlay && shutterSwitch.IsEffectivelyEnabled,
            "The capture and shutter preferences were not applied.");
        Capture(Proof("02-app-behaviour-enabled.png"));

        try
        {
            SelectGame(game);
            await WaitFor(() => PlayGame.IsEffectivelyVisible && PlayGame.IsEnabled, "The fixture game could not be launched from Game Details.");
            Capture(Proof("03-game-details-before.png"));
            PlayGame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => WindowsCaptureShortcut.ForegroundWindow() is { } window &&
                _sessions.RunningGameId(window.ProcessId) == game.Id && NoticeHasText("Active · F12 to capture"),
                "The tracked fixture game did not gain focus and show its ready notice.");
            var target = WindowsCaptureShortcut.ForegroundWindow()!.Value;
            using var fixtureProcess = Process.GetProcessById(target.ProcessId);
            Require(fixtureProcess.Id != Environment.ProcessId && _playing.Contains(game.Id) && _captureShortcut == null,
                "The fixture needs a separately tracked game process and fixture-only key dispatch.");
            CaptureNotice("05-overlay-ready.png");
            var before = await Task.Run(() => WindowsGameCapture.Capture(target,
                () => WindowsCaptureShortcut.IsForeground(target), CancellationToken.None));
            await Task.Run(() => WriteCaptureProof(before, Proof("04-game-before.png")));
            Require(Originals().Length == 0, "The ready stage wrote an original before the shutter.");
            results.Add($"Ready notice with the real tracked foreground HWND. Capture frame {before.Width} × {before.Height}.");

            await CaptureScreenshot(target);
            Require(NoticeHasText("Screenshot saved") && WindowsCaptureShortcut.IsForeground(target),
                "The success notice did not appear, the game lost focus, or capture failed. " + _lastStatusMessage);
            CaptureNotice("06-overlay-saved.png");
            var saved = Originals();
            Require(saved is [{ }], "One shutter dispatch must create one original.");
            await Task.Run(() => VerifySavedCapture(saved[0], before, Proof("07-saved-original.png")));
            Require(_captureVerificationShutter != null, "A successful capture did not schedule the shutter.");
            var played = await _captureVerificationShutter!;
            results.Add($"Saved full-size original on a {saved[0].Length}-character path: {Path.GetRelativePath(run, saved[0])}.");
            results.Add($"Windows accepted the shutter cue: {played}.");

            // Bring the launcher forward while the game remains tracked.
            RestoreWindow();
            await WaitFor(() => WindowsCaptureShortcut.ForegroundWindow()?.ProcessId == Environment.ProcessId,
                "The fixture could not move foreground focus away from the game.");
            await WaitFor(() => _captureNotice == null, "The capture notice remained visible away from the game.");
            var untracked = WindowsCaptureShortcut.ForegroundWindow()!.Value;
            await CaptureScreenshot(target);
            await CaptureScreenshot(untracked);
            Require(Originals().Length == 1 && _captureNotice == null,
                "A stale or untracked window was allowed to capture.");
            Navigate(Page.Behaviour);
            await WaitFor(() => CaptureSwitch("Shutter sound") != null, "App Behaviour did not reopen.");
            Capture(Proof("08-untracked-foreground.png"));
            CaptureSwitch("Shutter sound")!.IsChecked = false;
            Require(_store.Load().Preferences.DisableCaptureShutterSound, "The shutter mute preference did not save.");

            Require(FocusFixtureWindow(target.Handle), "The fixture game could not return to the foreground.");
            await WaitFor(() => WindowsCaptureShortcut.IsForeground(target),
                "Windows did not put the fixture game back in the foreground.");
            var lastShutter = _captureVerificationShutter;
            await CaptureScreenshot(target);
            Require(Originals().Length == 2 && NoticeHasText("Screenshot saved") &&
                ReferenceEquals(lastShutter, _captureVerificationShutter), "Muted capture must save without scheduling a shutter.");
            CaptureNotice("09-overlay-saved-muted.png");
            results.Add("Foreground gate rejected the background game and untracked foreground launcher. Muted capture saved without scheduling sound.");

            var interrupted = CaptureScreenshot(target);
            Require(_captureInProgress, "The cancellation fixture never started a capture.");
            StopCaptureTracking();
            captureSwitch = CaptureSwitch("Capture screenshots")!;
            captureSwitch.IsChecked = false;
            await interrupted;
            await CaptureScreenshot(target);
            Require(Originals().Length == 2 && _captureLifetime == null && _captureNotice == null &&
                Directory.GetFiles(originals).Length == 2, "A cancelled or disabled capture published an extra file or staged a partial original.");
            Require(!_store.Load().Preferences.EnableLooseyOverlay, "Disabling capture did not save.");
            RestoreWindow();
            captureSwitch.FindAncestorOfType<HeaderedContentControl>()?.BringIntoView();
            await Task.Delay(100);
            Capture(Proof("10-app-behaviour-cancelled.png"));
            results.Add("Disabling capture cancelled an in-flight request, closed the notice, and rejected subsequent capture.");

            File.WriteAllText(closeGame, "");
            await WaitFor(() => fixtureProcess.HasExited && !_playing.Contains(game.Id),
                "The fixture game did not exit and stop being tracked.");
            SelectGame(game);
            var manager = ShowCaptureManager(null, null, game, CancellationToken.None, originals);
            await WaitFor(() => DialogHost.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Open original")),
                "My captures did not list the actual saved fixture originals.");
            Capture(Proof("11-my-captures.png"));
            DialogHost.DismissTop();
            await manager;

            var hdrFolder = LooseyCaptureFiles.GetGameFolder("synthetic-hdr", _captureVerificationPictures);
            if (hdrFolder.Length < 230) hdrFolder = Path.Combine(hdrFolder, new string('x', 230 - hdrFolder.Length));
            var hdrPathLength = await Task.Run(() => VerifyCaptureHdr(hdrFolder, Proof("12-synthetic-hdr.jxr"), Proof("12-synthetic-hdr-preview.png")));
            results.Add($"Synthetic half-float HDR values round-tripped byte-for-byte on a {hdrPathLength}-character JPEG XR path and produced a tone-mapped PNG.");
            await File.WriteAllLinesAsync(reportPath, results);
        }
        finally
        {
            StopCaptureTracking();
            File.WriteAllText(closeGame, "");
            _captureVerificationPictures = null;
        }

        string Proof(string name) => Path.Combine(run, name);
        string[] Originals() => Directory.Exists(originals) ? Directory.GetFiles(originals, "*", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetExtension(path) is ".png" or ".jxr").ToArray() : [];
        bool NoticeHasText(string value) => _captureNotice?.GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.Text == value) == true;
        ToggleSwitch? CaptureSwitch(string name) => PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
            .FirstOrDefault(toggle => AutomationProperties.GetName(toggle) == name);

        void CaptureNotice(string fileName)
        {
            Require(_captureNotice is { IsVisible: true, IsActive: false, ShowInTaskbar: false },
                "The actual overlay window must be visible without taking focus.");
            CaptureControl(_captureNotice!, Proof(fileName));
        }
    }

    private static void WriteCaptureProof(CapturePixels frame, string png)
    {
        if (frame.Hdr)
        {
            var jxr = Path.ChangeExtension(png, ".jxr");
            WindowsCaptureEncoder.Write(jxr, frame);
            File.WriteAllBytes(png, WindowsCaptureEncoder.CreateSdrPreview(jxr, Math.Max(frame.Width, frame.Height), CancellationToken.None));
        }
        else WindowsCaptureEncoder.Write(png, frame);
    }

    private static void VerifySavedCapture(string path, CapturePixels before, string proof)
    {
        if (before.Hdr)
        {
            var saved = WindowsCaptureEncoder.ReadJpegXr(path);
            Require(saved.Width == before.Width && saved.Height == before.Height &&
                saved.Bytes.AsSpan().SequenceEqual(before.Bytes), "The original HDR pixels differ from the fixture window.");
            File.WriteAllBytes(proof, WindowsCaptureEncoder.CreateSdrPreview(path, Math.Max(saved.Width, saved.Height), CancellationToken.None));
            return;
        }

        using var stream = File.OpenRead(path);
        using var original = SKBitmap.Decode(stream);
        Require(original != null && original.Width == before.Width && original.Height == before.Height, "The SDR original lost its dimensions.");
        var expected = SKColor.Parse(CaptureFixtureGame.Swatch);
        var actual = original!.GetPixel(original.Width / 4, 2 * original.Height / 3);
        Require(actual == expected, $"The saved original did not contain the fixture swatch: {actual}.");
        File.Copy(path, proof);
    }

    private static int VerifyCaptureHdr(string folder, string proof, string preview)
    {
        var pixels = new CapturePixels(96, 64, true, new byte[96 * 64 * 8]);
        var samples = MemoryMarshal.Cast<byte, Half>(pixels.Bytes.AsSpan());
        for (var index = 0; index < samples.Length; index += 4)
        {
            samples[index] = (Half)2.5;
            samples[index + 1] = (Half).5;
            samples[index + 2] = (Half)(-.125);
            samples[index + 3] = (Half)1;
        }
        var original = LooseyCaptureFiles.SaveOriginal(folder, DateTime.UtcNow, pixels, CancellationToken.None);
        var decoded = WindowsCaptureEncoder.ReadJpegXr(original);
        Require(pixels.Bytes.AsSpan().SequenceEqual(decoded.Bytes), "Lossless JPEG XR changed the HDR fixture pixels.");
        File.Copy(original, proof);
        File.WriteAllBytes(preview, WindowsCaptureEncoder.CreateSdrPreview(original, 48, CancellationToken.None));
        using var image = SKBitmap.Decode(preview);
        Require(image is { Width: 48, Height: 32 }, "The HDR preview did not decode with expected dimensions.");
        return original.Length;
    }

    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FocusFixtureWindow(nint window);
}

internal sealed class CaptureFixtureGame(Process parent, string closeSignal) : Application
{
    internal const string Title = "Orbit Range";
    internal const string Swatch = "#44B69B";

    internal static int Run(string parentId, string closeSignal)
    {
        if (!OperatingSystem.IsWindows() || !Int32.TryParse(parentId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return 1;
        using var parent = Process.GetProcessById(id);
        return AppBuilder.Configure(() => new CaptureFixtureGame(parent, closeSignal)).UsePlatformDetect()
            .StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new Window
            {
                Title = Title + " · Capture fixture",
                Width = 900,
                Height = 520,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = Brush.Parse("#111B35"),
                Content = BuildScene()
            };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
            timer.Tick += (_, _) =>
            {
                if (parent.HasExited || File.Exists(closeSignal)) window.Close();
            };
            window.Opened += (_, _) =>
            {
                window.Activate();
                AllowSetForegroundWindow(parent.Id);
                timer.Start();
            };
            window.Closed += (_, _) => timer.Stop();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static Grid BuildScene()
    {
        var scene = new Grid { RowDefinitions = RowDefinitions.Parse("*,*"), ColumnDefinitions = ColumnDefinitions.Parse("*,*") };
        var label = new StackPanel
        {
            Margin = new Thickness(36, 0), Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = Title, Foreground = Brushes.White, FontSize = 44, FontWeight = FontWeight.Bold },
                new TextBlock { Text = "Windowed screenshot fixture", Foreground = Brush.Parse("#B8C7EB"), FontSize = 18 }
            }
        };
        scene.Children.Add(label);
        AddSwatch("#3D50A0", 0, 1);
        AddSwatch(Swatch, 1, 0);
        AddSwatch("#E4AD57", 1, 1);
        return scene;

        void AddSwatch(string colour, int row, int column)
        {
            var swatch = new Border { Background = Brush.Parse(colour) };
            Grid.SetRow(swatch, row);
            Grid.SetColumn(swatch, column);
            scene.Children.Add(swatch);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
