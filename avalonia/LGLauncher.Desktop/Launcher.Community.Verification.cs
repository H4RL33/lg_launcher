using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LGLauncher.Components;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private async Task VerifyCommunityHub(string captures, (int Width, int Height)[] sizes)
    {
        if (!OperatingSystem.IsWindows()) return;
        var game = _library.Games.First(item => item.SteamId > 0);
        var folder = Directory.CreateDirectory(Path.Combine(captures, "community-originals")).FullName;
        var originalPath = Path.Combine(folder, "fixture.png");
        byte[] original;
        using (var artwork = typeof(Launcher).Assembly.GetManifestResourceStream("LGLauncher.Welcome.jpg"))
        using (var screenshot = SKBitmap.Decode(artwork))
        using (var png = screenshot.Encode(SKEncodedImageFormat.Png, 100))
        {
            original = png.ToArray();
        }
        await File.WriteAllBytesAsync(originalPath, original);
        await Task.Run(() => VerifyHdrDerivatives(Path.Combine(captures, "community-hdr-original.jxr")));

        using var fixture = new CommunityFixture((uint)game.SteamId);
        using var client = new SocialAccountsClient(new Uri("https://community.fixture/"), fixture);
        var previousClient = _socialAccounts;
        _socialAccounts = client;
        var session = new SocialSession { AccessToken = new string('a', 64), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        try
        {
            SetSocialSession(session);
            var hub = ShowCommunityHub((uint)game.SteamId, game, folder);
            await WaitFor(() => TextVisible("No screenshots have been shared here yet."), "The empty hub did not load.");
            PressButton("My captures");
            await WaitFor(() => FindCommunityButton("Prepare preview") is { IsEnabled: true },
                "The screenshot manager did not find the isolated original.");
            await WaitFor(() => ActiveModDialog!.GetVisualDescendants().OfType<ProgressBar>().Any(bar =>
                bar.Value == CommunityFixture.ProfileBytes && bar.Maximum == 1_000_000_000 &&
                AutomationProperties.GetName(bar) == "Account storage usage"),
                "The screenshot manager did not display the account's shared 1 GB allowance.");
            Require(FindCommunityButton("Post screenshot")?.IsEnabled == false, "A post was available before preparing the derivative.");
            var notify = ActiveModDialog!.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => AutomationProperties.GetName(toggle) == "Notify friends");
            notify.IsChecked = true;
            PressButton("Prepare preview");
            await WaitFor(() => FindCommunityButton("Post screenshot")?.IsEnabled == true,
                "The screenshot manager did not prepare the AVIF derivative.");
            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Community Hub fixture did not resize.");
                UpdateLayout();
                Require(FindCommunityButton("Post screenshot") is { IsEffectivelyVisible: true } &&
                    ActiveModDialog!.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.IsEffectivelyVisible && label.Text?.EndsWith("MB · AVIF", StringComparison.Ordinal) == true),
                    "The screenshot manager's output size or post button fell outside the viewport.");
                Capture(Path.Combine(captures, $"community-capture-manager-{width}.png"));
            }
            fixture.RejectUploadForQuota = true;
            PressButton("Post screenshot");
            await WaitFor(() => TextVisible("This screenshot would exceed your 1 GB account storage allowance.") &&
                TextVisible("Account storage · 1 GB of 1 GB used"),
                "The upload form did not show the quota rejection and refreshed storage usage.");
            fixture.RejectUploadForQuota = false;
            PressButton("Post screenshot");
            await WaitFor(() => FindCommunityButton("View screenshot") != null, "The posted screenshot did not appear in the hub.");
            Require(fixture.Uploaded is { Length: > 12 } bytes && bytes.AsSpan(4, 8).SequenceEqual("ftypavif"u8) &&
                (await File.ReadAllBytesAsync(originalPath)).SequenceEqual(original),
                "Publishing must upload AVIF while preserving the local original.");
            PressButton("My captures");
            await WaitFor(() => ActiveModDialog!.GetVisualDescendants().OfType<ProgressBar>().Any(bar =>
                bar.Value == CommunityFixture.ProfileBytes + fixture.Uploaded!.Length &&
                bar.Maximum == 1_000_000_000), "The account's used space did not reflect the published screenshot.");
            ActiveModDialog!.Close();

            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Community Hub did not resize.");
                UpdateLayout();
                Capture(Path.Combine(captures, $"community-hub-{width}.png"));
            }
            PressButton("View screenshot");
            await WaitFor(() => ActiveModDialog?.GetVisualDescendants().OfType<Image>().Any(image =>
                AutomationProperties.GetName(image) == "Shared screenshot" && image.Source != null) == true,
                "The shared image did not display.");
            Capture(Path.Combine(captures, "community-post-preview.png"));
            ActiveModDialog!.Close();

            PressButton("Make public");
            await WaitFor(() => FindCommunityButton("Make friends only") != null, "The hub did not display the changed visibility.");
            PressButton("Delete post");
            await WaitFor(() => FindCommunityButton("Delete") != null, "The hub did not confirm deletion.");
            PressButton("Delete");
            await WaitFor(() => TextVisible("No screenshots have been shared here yet."), "The deleted screenshot remained in the hub.");
            ActiveModDialog!.Close();
            await hub;
        }
        finally
        {
            DialogHost.CloseAll();
            SetSocialSession(null);
            _socialAccounts = previousClient;
        }

        Button? FindCommunityButton(string label) => ActiveModDialog?.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => Equals(button.Content, label));
        bool TextVisible(string text) => ActiveModDialog?.GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.IsEffectivelyVisible && label.Text == text) == true;
        void PressButton(string label) => FindCommunityButton(label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void VerifyHdrDerivatives(string path)
    {
        var pixels = new CapturePixels(96, 64, true, new byte[96 * 64 * 8]);
        var samples = MemoryMarshal.Cast<byte, Half>(pixels.Bytes.AsSpan());
        for (var i = 0; i < samples.Length; i += 4)
        {
            samples[i] = (Half)1.75f;
            samples[i + 1] = (Half).48f;
            samples[i + 2] = (Half).25f;
            samples[i + 3] = (Half)1;
        }
        WindowsCaptureEncoder.Write(path, pixels);
        var original = File.ReadAllBytes(path);
        var capture = new LocalCapture(path, DateTime.Now);
        var (hdr, preview) = EncodeCapture(capture, 48, 80, toneMap: false, CancellationToken.None);
        var (sdr, _) = EncodeCapture(capture, 48, 80, toneMap: true, CancellationToken.None);
        Require(hdr.Width == 48 && hdr.Height == 32 && hdr.MediaType == SocialAccountsClient.JpegXrMediaType &&
            preview is { Length: > 0 }, "The HDR derivative did not resize and preserve the JPEG XR format.");
        Require(sdr.Width == 48 && sdr.Height == 32 && sdr.MediaType == SocialAccountsClient.AvifMediaType &&
            sdr.Bytes.AsSpan(4, 8).SequenceEqual("ftypavif"u8) && File.ReadAllBytes(path).SequenceEqual(original),
            "Tone mapping must produce a resized AVIF while preserving the local HDR original.");
    }

    private sealed class CommunityFixture(uint appId) : HttpMessageHandler
    {
        internal const int ProfileBytes = 65_560;
        private CommunityScreenshot? _post;
        internal bool RejectUploadForQuota { get; set; }
        internal byte[]? Uploaded { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not { } uri || request.Headers.Authorization?.Parameter != new string('a', 64))
                return new(HttpStatusCode.Unauthorized);

            if (request.Method == HttpMethod.Get && uri.AbsolutePath == "/v1/me/storage")
            {
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        usedBytes = RejectUploadForQuota ? 1_000_000_000 : ProfileBytes + (_post?.SizeBytes ?? 0),
                        limitBytes = 1_000_000_000
                    })
                };
            }

            var path = $"/v1/community/games/{appId}/screenshots";
            if (uri.AbsolutePath == path)
            {
                if (request.Method == HttpMethod.Get)
                {
                    var posts = _post != null ? new[] { _post } : [];
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new CommunityScreenshotPage(posts, null)) };
                }
                if (request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "image/avif" &&
                    uri.Query == "?visibility=friends&notifyFriends=true" &&
                    request.Headers.TryGetValues("Idempotency-Key", out var values) && Guid.TryParse(values.Single(), out _))
                {
                    if (RejectUploadForQuota)
                    {
                        return new(HttpStatusCode.Conflict)
                        {
                            Content = JsonContent.Create(new { code = "storage_quota_exceeded" })
                        };
                    }
                    Uploaded = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                    _post = new(Guid.NewGuid(), "screenshot", appId, "Fixture Player", "friends", "image/avif",
                        Uploaded.Length, DateTimeOffset.UtcNow, true);
                    return new(HttpStatusCode.Created) { Content = JsonContent.Create(_post) };
                }
            }
            if (_post is { } post && uri.AbsolutePath == $"{path}/{post.Id}/image" && Uploaded is { } bytes)
            {
                var content = new ByteArrayContent(bytes);
                content.Headers.ContentType = new MediaTypeHeaderValue("image/avif");
                return new(HttpStatusCode.OK) { Content = content };
            }
            if (_post is { } existing && uri.AbsolutePath == $"{path}/{existing.Id}")
            {
                if (request.Method == HttpMethod.Patch)
                {
                    _post = existing with { Visibility = "public" };
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(_post) };
                }
                if (request.Method == HttpMethod.Delete)
                {
                    _post = null;
                    return new(HttpStatusCode.NoContent);
                }
            }
            return new(HttpStatusCode.NotFound);
        }
    }
}
