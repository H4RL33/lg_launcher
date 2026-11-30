using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private sealed record LocalCapture(string Path, DateTime TakenAt)
    {
        internal bool IsHdr => System.IO.Path.GetExtension(Path).Equals(".jxr", StringComparison.OrdinalIgnoreCase);
    }

    partial void OpenGameCaptureManager(Game game)
    {
        if (!_closed && !DialogHost.HasModal)
        {
            _ = ShowCaptureManager(SocialEnabled ? _socialAccounts : null, _socialSession, game,
                _socialFriendsLifetime?.Token ?? CancellationToken.None);
        }
    }

    private async Task<bool> ShowCaptureManager(SocialAccountsClient? client, SocialSession? session, Game game,
        CancellationToken hubToken, string? fixtureCaptureFolder = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(hubToken);
        var token = lifetime.Token;
        var canPost = client != null && session != null && game.SteamId > 0;
        var status = Label("Looking for captures…", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        (Control View, Action Refresh)? storage = canPost && client is { } accountClient && session is { } accountSession
            ? BuildAccountStorage(accountClient, accountSession, token, compact: true) : null;
        var dialog = new ModalDialog("My captures", 620, header: storage?.View, footerLeading: status);
        dialog.Closed += (_, _) => lifetime.Cancel();
        using var closeOnSignOut = hubToken.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => dialog.Close()));

        LocalCapture? selected = null;
        var size = 0u;
        var visibility = "friends";
        var toneMap = false;
        var quality = new NumericUpDown
        {
            Value = 80, Minimum = 1, Maximum = 100, Increment = 1,
            FormatString = "0", Width = 110, HorizontalAlignment = HorizontalAlignment.Right, Classes = { "lg-number" }
        };
        AutomationProperties.SetName(quality, "Quality");
        var notify = CompactToggle(false);
        AutomationProperties.SetName(notify, "Notify friends");
        var convert = CompactToggle(false);
        AutomationProperties.SetName(convert, "Convert HDR to SDR");
        var convertRow = PreferenceRow("Convert HDR to SDR", convert);
        var preview = new Image { Stretch = Stretch.Uniform, MaxHeight = 230, IsVisible = false };
        AutomationProperties.SetName(preview, "Screenshot upload preview");
        Bitmap? bitmap = null;
        EncodedCommunityScreenshot? encoded = null;
        var busy = false;
        var post = DialogActions(dialog, "Post screenshot", null, defaultAction: false);
        Click(post, () => _ = Post());
        post.IsEnabled = false;
        post.IsVisible = canPost;
        var shown = ShowModal(dialog);

        try
        {
            var folder = fixtureCaptureFolder ?? LooseyCaptureFiles.GetGameFolder(game.Id);
            var captures = await Task.Run(() => FindLocalCaptures(folder, token), token);
            if (!token.IsCancellationRequested)
            {
                if (captures.Length == 0)
                {
                    status.Text = "No captures for this game. Enable Loosey Overlay in App Behaviour and press F12 while playing.";
                }
                else
                {
                    ShowOptions(captures);
                }
            }
        }
        catch (Exception error) when (IsCommunityError(error))
        {
            if (!token.IsCancellationRequested) status.Text = "Could not read the local captures.";
        }
        var posted = await shown;
        preview.Source = null;
        bitmap?.Dispose();
        return posted;

        void ShowOptions(LocalCapture[] captures)
        {
            var current = selected = captures[0];
            var compression = new StackPanel { Spacing = 6 };
            var createPreview = ActionButton("Prepare preview", null, "quiet");
            var capturePicker = BuildChoicePicker("Capture", captures, current,
                capture => $"{capture.TakenAt:g}{(capture.IsHdr ? " · HDR" : "")}", choice =>
                {
                    selected = choice;
                    ClearPreview();
                    return true;
                });
            var sizes = new[] { 0u, 2160u, 1440u, 1080u, 720u };
            var sizePicker = BuildChoicePicker("Longest edge", sizes, size,
                value => value == 0 ? "Original dimensions" : $"{value} px", value =>
                {
                    size = value;
                    ClearPreview();
                    return true;
                });
            var visibilityPicker = BuildChoicePicker("Visibility", new[] { "friends", "public" }, visibility,
                value => value == "friends" ? "Friends only" : "Public", value =>
                {
                    visibility = value;
                    return true;
                });
            Click(createPreview, () => _ = Prepare());
            Field(compression, "Longest edge", sizePicker);
            compression.Children.Add(PreferenceRow("Quality", quality));
            dialog.Body.Children.Clear();
            Field(dialog.Body, "Capture", capturePicker);
            var viewOriginal = ActionButton("Open original", () =>
            {
                if (selected == null) return;
                try
                {
                    Process.Start(new ProcessStartInfo(selected.Path) { UseShellExecute = true })?.Dispose();
                }
                catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
                {
                    status.IsVisible = true;
                    status.Text = "Could not open the original. Check that you have an app for this image format.";
                }
            }, "quiet");
            dialog.Body.Children.Add(Actions(viewOriginal));
            if (canPost)
            {
                dialog.Body.Children.Add(convertRow);
                dialog.Body.Children.Add(compression);
                Field(dialog.Body, "Visibility", visibilityPicker);
                dialog.Body.Children.Add(PreferenceRow("Notify friends", notify));
                dialog.Body.Children.Add(Actions(createPreview));
            }
            status.IsVisible = canPost;
            dialog.Body.Children.Add(preview);
            quality.ValueChanged += (_, _) => ClearPreview();
            convert.IsCheckedChanged += (_, _) =>
            {
                toneMap = convert.IsChecked == true;
                ClearPreview();
            };
            ClearPreview();

            void UpdateControls()
            {
                var hdr = selected?.IsHdr == true;
                convertRow.IsVisible = hdr;
                dialog.Body.IsEnabled = !busy;
                compression.IsEnabled = !busy;
                convert.IsEnabled = !busy;
                post.IsEnabled = !busy && encoded is { Bytes.Length: > 0 and <= SocialAccountsClient.MaxSharedScreenshotBytes };
            }

            void ClearPreview()
            {
                encoded = null;
                preview.Source = null;
                preview.IsVisible = false;
                bitmap?.Dispose();
                bitmap = null;
                status.Text = canPost ? "Publishing leaves the original in Loosey Captures." : "";
                UpdateControls();
            }

            async Task Prepare()
            {
                if (busy || selected is not { } capture || token.IsCancellationRequested) return;
                ClearPreview();
                busy = true;
                UpdateControls();
                status.Text = "Preparing screenshot…";
                try
                {
                    var chosenSize = size;
                    var chosenQuality = decimal.ToInt32(quality.Value ?? 80);
                    var mapHdr = toneMap;
                    var result = await Task.Run(() => EncodeCapture(capture, chosenSize, chosenQuality, mapHdr, token), token);
                    token.ThrowIfCancellationRequested();
                    encoded = result.Encoded;
                    if (result.Preview != null)
                    {
                        using var stream = new MemoryStream(result.Preview, writable: false);
                        preview.Source = bitmap = new Bitmap(stream);
                        preview.IsVisible = true;
                    }
                    var encodedSize = FormatAccountBytes(encoded.Bytes.Length);
                    status.Text = encoded.Bytes.Length > SocialAccountsClient.MaxSharedScreenshotBytes
                        ? $"{encodedSize}. Choose a smaller image or lower quality to fit the 6 MB limit."
                        : $"{encodedSize} · {(mapHdr || !capture.IsHdr ? "AVIF" : "HDR JPEG XR")}";
                }
                catch (Exception error) when (IsCommunityError(error))
                {
                    if (!token.IsCancellationRequested)
                    {
                        status.Text = error is InvalidDataException ? error.Message : "Could not prepare this screenshot.";
                    }
                }
                finally
                {
                    busy = false;
                    if (!token.IsCancellationRequested) UpdateControls();
                }
            }
        }

        async Task Post()
        {
            if (busy || token.IsCancellationRequested || encoded is not { } upload || client == null || session == null) return;
            var settings = (Visibility: visibility, Notify: notify.IsChecked == true);
            busy = true;
            post.IsEnabled = false;
            dialog.Body.IsEnabled = false;
            status.Text = "Posting screenshot…";
            try
            {
                var appId = (uint)game.SteamId;
                var uploadId = await Task.Run(() => CommunityUploadId(appId, upload, settings.Visibility, settings.Notify), token);
                await client.PostCommunityScreenshot(session, appId, upload.Bytes, upload.MediaType,
                    settings.Visibility, settings.Notify, uploadId, token);
                if (!token.IsCancellationRequested && ReferenceEquals(session, _socialSession)) dialog.Close(true);
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (!token.IsCancellationRequested)
                {
                    if (error is SocialAccountException { IsStorageQuotaExceeded: true }) storage?.Refresh();
                    status.Text = CommunityErrorMessage(error, "Could not post the screenshot. Try again.");
                }
            }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested) post.IsEnabled = dialog.Body.IsEnabled = true;
            }
        }
    }

    private static Guid CommunityUploadId(uint appId, EncodedCommunityScreenshot upload, string visibility, bool notify)
    {
        // The same derivative and options retry the same post after a lost reply or an app restart.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var scope = $"{appId.ToString(CultureInfo.InvariantCulture)}:{upload.MediaType}:{visibility}:{notify}:";
        hash.AppendData(Encoding.ASCII.GetBytes(scope));
        hash.AppendData(upload.Bytes);
        var digest = hash.GetHashAndReset();
        return new Guid(digest.AsSpan(0, 16));
    }

    private static LocalCapture[] FindLocalCaptures(string folder, CancellationToken token)
    {
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).EnumerateFiles().Where(file =>
        {
            token.ThrowIfCancellationRequested();
            return file.Extension is ".png" or ".jxr" &&
                (file.Attributes & FileAttributes.ReparsePoint) == 0;
        }).OrderByDescending(file => file.LastWriteTimeUtc).Take(100)
            .Select(file => new LocalCapture(file.FullName, file.LastWriteTime)).ToArray();
    }

    private static (EncodedCommunityScreenshot Encoded, byte[]? Preview) EncodeCapture(LocalCapture capture,
        uint size, int quality, bool toneMap, CancellationToken token)
    {
        using var original = File.OpenRead(capture.Path);
        if (original.Length is <= 0 or > 128 * 1024 * 1024)
        {
            throw new InvalidDataException("The original exceeds the screenshot editor’s input limit.");
        }
        if (capture.IsHdr && !toneMap)
        {
            var hdr = CommunityScreenshotImage.ResizeHdr(WindowsCaptureEncoder.ReadJpegXr(capture.Path), size, token);
            var bytes = WindowsCaptureEncoder.EncodeJpegXr(hdr, quality);
            token.ThrowIfCancellationRequested();
            var hdrPreview = WindowsCaptureEncoder.CreateSdrPreview(bytes, 1440, token);
            return (new(bytes, SocialAccountsClient.JpegXrMediaType, (uint)hdr.Width, (uint)hdr.Height), hdrPreview);
        }
        using Stream? mapped = capture.IsHdr
            ? new MemoryStream(WindowsCaptureEncoder.CreateSdrPreview(capture.Path, size == 0 ? 8192 : (int)size, token), writable: false)
            : null;
        var encoded = CommunityScreenshotImage.EncodeSdr(mapped ?? original, size, quality);
        token.ThrowIfCancellationRequested();
        return (encoded, CommunityScreenshotImage.AvifPreview(encoded.Bytes));
    }
}
