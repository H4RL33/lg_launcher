using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ImageMagick;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const int CommunityAttachmentLimit = 1_000_000;
    private const int CommunityAttachmentCount = 3;

    private Control BuildCommunityComposer(CommunityHubLocation location)
    {
        var status = CommunityStatus("Loading composer…");
        var form = new StackPanel { Name = "CommunityComposerForm", Spacing = 14 };
        var page = new StackPanel
        {
            Name = "CommunityComposerPage", Spacing = 16, MaxWidth = 760,
            Children = { status, form }
        };
        WithCommunityPage(page, status, async (client, session, token) =>
        {
            var game = await ResolveCommunityGame(client, session, location, token);
            token.ThrowIfCancellationRequested();
            if (game == null)
            {
                status.Text = "Link this game to the catalogue before posting.";
                form.Children.Add(ActionButton("Open Community Hub", () => OpenHub(location), "quiet"));
                return;
            }

            var hub = location with { GameId = game.Id, PostId = null, Review = false, LegacyScreenshot = null };
            var mode = location.Review ? "review" : "text";
            var title = CommunityTextField(null, "Title", 160);
            var body = CommunityTextField(null, "Post text", 8_000, multiline: true);
            var specs = CommunityTextField(null, "System specs", 500);
            var source = CommunityTextField(null, "Game source", 120);
            var shareSnapshot = CompactToggle(false);
            var shareCurrent = CompactToggle(false);
            var playtime = Label("", muted: true);
            var optionRows = new StackPanel { Spacing = 7 };
            var options = new List<TextBox>();
            var optionAdd = ActionButton("Add answer", null, "quiet");
            var mediaRows = new StackPanel { Spacing = 8 };
            var imageSlots = Enumerable.Range(1, CommunityAttachmentCount).Select(index => CreateAttachmentSlot(index, token)).ToArray();
            var preserveHdr = CompactToggle(false);
            var reviewFields = new StackPanel { Spacing = 12 };
            var visibilityField = new StackPanel { Spacing = 5 };
            var verdictField = new StackPanel { Spacing = 5 };
            var reload = ActionButton("Reload latest review", null, "quiet");
            var publish = ActionButton("Publish post", null, "primary");
            var cancel = ActionButton("Cancel", () => MoveInHistory(-1), "quiet");
            var gameTitle = Label(game.Title, muted: true);
            var audience = "friends";
            var verdict = "recommended";
            var reviewLoaded = false;
            CommunityReview? current = null;
            Guid requestId = Guid.NewGuid();
            string? requestSignature = null;
            (string? Title, string? Body) postDraft = default;
            (string? Title, string? Body) reviewDraft = default;

            Click(reload, () => _ = ReloadReview());
            Click(publish, () => _ = Publish());
            Click(optionAdd, AddOption);
            var modePicker = BuildChoicePicker("Post type", new[] { "text", "gallery", "poll", "review" }, mode,
                value => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value), value =>
                {
                    if ((mode == "review") != (value == "review"))
                    {
                        if (mode == "review") reviewDraft = (title.Text, body.Text);
                        else postDraft = (title.Text, body.Text);
                        (title.Text, body.Text) = value == "review" ? reviewDraft : postDraft;
                    }
                    mode = value;
                    _ = ShowMode();
                    return true;
                });
            form.Children.Add(gameTitle);
            if (location.PostId == null) Field(form, "Post type", modePicker);
            Field(form, "Title", title);
            Field(form, "Text", body);
            form.Children.Add(mediaRows);
            form.Children.Add(optionRows);
            form.Children.Add(reviewFields);
            form.Children.Add(visibilityField);
            form.Children.Add(Actions(cancel, publish, reload));
            foreach (var slot in imageSlots) mediaRows.Children.Add(slot);
            if (OperatingSystem.IsWindows())
                mediaRows.Children.Add(PreferenceRow("Preserve HDR in JPEG XR images", preserveHdr));
            AddOption();
            AddOption();
            reviewFields.Children.Add(verdictField);
            Field(reviewFields, "System specs (optional)", specs);
            Field(reviewFields, "Game source (optional)", source);
            reviewFields.Children.Add(PreferenceRow("Share playtime at review", shareSnapshot));
            reviewFields.Children.Add(PreferenceRow("Keep current playtime up to date", shareCurrent));
            reviewFields.Children.Add(playtime);
            await ShowMode();

            async Task ShowMode()
            {
                var isReview = mode == "review";
                form.IsEnabled = false;
                try
                {
                    if (isReview && !reviewLoaded) await LoadReview();
                    token.ThrowIfCancellationRequested();
                    PageTitle.Text = isReview ? current == null ? "Write a review" : "Edit review" : "Create post";
                    publish.Content = isReview ? current == null ? "Publish review" : "Save review" : "Publish post";
                    reviewFields.IsVisible = isReview;
                    optionRows.IsVisible = mode == "poll";
                    mediaRows.IsVisible = mode is "text" or "gallery";
                    reload.IsVisible = false;
                    for (var index = 1; index < imageSlots.Length; index++) imageSlots[index].IsVisible = mode == "gallery";
                    shareSnapshot.IsEnabled = location.LocalGame != null || current?.Revision.ReviewPlaySeconds != null;
                    shareCurrent.IsEnabled = location.LocalGame != null || current?.ShareCurrentPlaytime == true;
                    playtime.Text = location.LocalGame is { } local
                        ? $"Playtime tracked by Loosey Launcher · {CommunityPlaytime(CommunityPlaytime(local))}"
                        : "Open the hub from a local library game to share its tracked playtime.";
                    status.Text = "";
                    status.IsVisible = false;
                    UpdateChoices();
                }
                catch (Exception error) when (IsCommunityError(error))
                {
                    if (token.IsCancellationRequested) return;
                    status.Text = CommunityPageError(error, "Could not load your review.");
                    status.IsVisible = true;
                    reload.IsVisible = isReview;
                }
                finally
                {
                    if (!token.IsCancellationRequested) form.IsEnabled = true;
                    publish.IsEnabled = !isReview || reviewLoaded;
                }
            }

            async Task LoadReview()
            {
                CommunityReviewResult? loaded = null;
                try
                {
                    loaded = await client.CommunityCommand<CommunityReviewResult>(session, "reviews",
                        location.PostId is { } reviewId ? new { action = "read", reviewId } : (object)new { action = "own", gameId = game.Id }, token);
                }
                catch (SocialAccountException error) when (location.PostId == null && error.Status == HttpStatusCode.NotFound) { }
                token.ThrowIfCancellationRequested();
                current = loaded?.Review;
                reviewLoaded = true;
                if (current is not { CanManage: true } existing) return;
                title.Text = existing.Revision.Title;
                body.Text = existing.Revision.Body;
                specs.Text = existing.Revision.Specs;
                source.Text = existing.Revision.Source;
                shareSnapshot.IsChecked = existing.Revision.ReviewPlaySeconds.HasValue;
                shareCurrent.IsChecked = existing.ShareCurrentPlaytime;
                audience = existing.Visibility;
                verdict = existing.Revision.Verdict;
            }

            async Task ReloadReview()
            {
                if (!form.IsEnabled || token.IsCancellationRequested) return;
                reviewLoaded = false;
                await ShowMode();
            }

            void UpdateChoices()
            {
                var audienceChoices = mode == "review" ? new[] { "friends", "public", "private" } : ["friends", "public"];
                if (!audienceChoices.Contains(audience)) audience = "friends";
                visibilityField.Children.Clear();
                Field(visibilityField, "Visibility", BuildChoicePicker("Visibility", audienceChoices, audience,
                    value => value == "private" ? "Only me" : VisibilityLabel(value), value =>
                    {
                        audience = value;
                        return true;
                    }));
                verdictField.Children.Clear();
                Field(verdictField, "Verdict", BuildChoicePicker("Verdict", new[] { "recommended", "mixed", "not_recommended" }, verdict,
                    ReviewVerdictLabel, value =>
                    {
                        verdict = value;
                        return true;
                    }));
            }

            void AddOption()
            {
                if (options.Count == 6) return;
                var option = CommunityTextField(null, $"Answer {options.Count + 1}", 120);
                options.Add(option);
                optionRows.Children.Remove(optionAdd);
                Field(optionRows, $"Answer {options.Count}", option);
                optionRows.Children.Add(optionAdd);
                optionAdd.IsEnabled = options.Count < 6;
            }

            async Task Publish()
            {
                if (!form.IsEnabled || !publish.IsEnabled || token.IsCancellationRequested) return;
                var titleText = title.Text?.Trim() ?? "";
                var bodyText = body.Text?.Trim() ?? "";
                var answers = options.Select(option => option.Text?.Trim() ?? "").Where(value => value.Length > 0).ToArray();
                var paths = imageSlots.Take(mode == "text" ? 1 : imageSlots.Length).Select(slot => slot.SelectedPath).OfType<string>().ToArray();
                status.IsVisible = true;
                if (titleText.Length == 0 || (mode is "text" or "review" && bodyText.Length == 0))
                {
                    status.Text = "Add a title and any required text.";
                    return;
                }
                var isReview = mode == "review";
                if (Encoding.UTF8.GetByteCount(titleText) > (isReview ? 320 : 512) ||
                    Encoding.UTF8.GetByteCount(bodyText) > (isReview ? 16_000 : 16_384) ||
                    (isReview && Encoding.UTF8.GetByteCount(source.Text ?? "") > 320))
                {
                    status.Text = "Shorten the title, text, or game source before publishing.";
                    return;
                }
                if (mode == "gallery" && paths.Length == 0)
                {
                    status.Text = "Select at least one image for the gallery.";
                    return;
                }
                if (mode == "poll" && (answers.Length < 2 || answers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != answers.Length ||
                    answers.Any(answer => Encoding.UTF8.GetByteCount(answer) > 160)))
                {
                    status.Text = "Enter at least two different short answers.";
                    return;
                }

                form.IsEnabled = false;
                status.Text = "Publishing…";
                try
                {
                    Guid postId;
                    if (mode == "review")
                    {
                        var local = location.LocalGame;
                        var shareCurrentPlaytime = shareCurrent.IsChecked == true;
                        long? trackedSeconds = local == null ? null : CommunityPlaytime(local);
                        var reviewPlaySeconds = shareSnapshot.IsChecked == true ? trackedSeconds ?? current?.Revision.ReviewPlaySeconds : null;
                        var currentPlaySeconds = shareCurrentPlaytime ? trackedSeconds ?? current?.CurrentPlaySeconds : null;
                        var saved = await client.CommunityCommand<CommunityReviewResult>(session, "reviews", new
                        {
                            action = "save", gameId = game.Id, expectedRevision = current?.Revision.Id, title = titleText, body = bodyText,
                            verdict, visibility = audience, specs = OptionalText(specs), gameSource = OptionalText(source), reviewPlaySeconds,
                            currentPlaySeconds, shareCurrentPlaytime
                        }, token);
                        if (saved.Review is not { } savedReview) throw new InvalidDataException("The service did not return the saved review.");
                        token.ThrowIfCancellationRequested();
                        RememberReviewPlaytimeSharing(local, game.Id, shareCurrentPlaytime);
                        postId = savedReview.Id;
                    }
                    else
                    {
                        var keepHdr = preserveHdr.IsChecked == true;
                        var images = mode is "text" or "gallery"
                            ? await Task.Run(() => paths.Select(path => EncodeCommunityAttachment(path, token, keepHdr)).ToArray(), token)
                            : [];
                        var imageSignatures = images.Select(image => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(image.Data))));
                        var signature = string.Join('\0', new[] { mode, titleText, bodyText, audience }.Concat(answers).Concat(imageSignatures));
                        if (signature != requestSignature)
                        {
                            requestId = Guid.NewGuid();
                            requestSignature = signature;
                        }
                        var created = await client.CommunityCommand<CommunityPostResult>(session, "posts", new
                        {
                            action = "create", gameId = game.Id, requestId, title = titleText, body = bodyText, kind = mode,
                            visibility = audience, images, options = mode == "poll" ? answers : []
                        }, token);
                        postId = created.Post.Id;
                    }
                    if (!token.IsCancellationRequested) OpenCommunityPost(hub with { PostId = postId, Review = mode == "review" });
                }
                catch (SocialAccountException error) when (error.Status == HttpStatusCode.PreconditionFailed)
                {
                    if (token.IsCancellationRequested) return;
                    status.Text = "Your review changed after you opened it. Reload the latest version before saving again.";
                    reload.IsVisible = true;
                    publish.IsEnabled = false;
                }
                catch (Exception error) when (IsCommunityError(error))
                {
                    if (!token.IsCancellationRequested) status.Text = error is InvalidDataException ? error.Message :
                        CommunityPageError(error, "Could not publish. Your draft is still here.");
                }
                finally
                {
                    if (!token.IsCancellationRequested) form.IsEnabled = true;
                }
            }
        });
        return page;
    }

    private MediaFileField CreateAttachmentSlot(int index, CancellationToken token) => new($"Image {index}", "No image selected",
        false, null, null, async () =>
        {
            try
            {
                var patterns = OperatingSystem.IsWindows() ? new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.jxr" } :
                    ["*.png", "*.jpg", "*.jpeg", "*.webp"];
                var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = $"Select image {index}", AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("Post images") { Patterns = patterns }]
                });
                return !token.IsCancellationRequested && result.FirstOrDefault()?.Path is { IsFile: true } path ? path.LocalPath : null;
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (!token.IsCancellationRequested) Status("Could not open the image picker.");
                return null;
            }
        });

    private static CommunityMedia EncodeCommunityAttachment(string path, CancellationToken token, bool preserveHdr = false)
    {
        token.ThrowIfCancellationRequested();
        using var original = File.OpenRead(path);
        if (original.Length is <= 0 or > 60_000_000) throw new InvalidDataException("Choose a source image under 60 MB.");
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var hdr = extension == ".jxr" && OperatingSystem.IsWindows();
        var format = extension switch
        {
            ".jpg" or ".jpeg" => MagickFormat.Jpeg,
            ".png" => MagickFormat.Png,
            ".webp" => MagickFormat.WebP,
            _ => MagickFormat.Unknown
        };
        if (format == MagickFormat.Unknown && !hdr) throw new InvalidDataException("Choose a PNG, JPEG, WebP, or supported JPEG XR image.");
        foreach (var longestEdge in new[] { 1600u, 1200u, 850u, 600u })
        {
            token.ThrowIfCancellationRequested();
            original.Position = 0;
            var encoded = hdr
                ? EncodeCapture(new LocalCapture(path, DateTime.UtcNow), longestEdge, 80, toneMap: !preserveHdr, token).Encoded
                : CommunityScreenshotImage.EncodeSdr(original, longestEdge, 80, format);
            if (encoded.Bytes.Length is > 0 and <= CommunityAttachmentLimit)
                return new CommunityMedia(encoded.MediaType, Convert.ToBase64String(encoded.Bytes));
        }
        throw new InvalidDataException("An image is still larger than 1 MB after resizing. Choose a smaller image.");
    }

    private static TextBox CommunityTextField(string? text, string name, int maximum, bool multiline = false)
    {
        var field = TextField(text, name);
        field.MaxLength = maximum;
        field.AcceptsReturn = multiline;
        field.TextWrapping = TextWrapping.Wrap;
        if (multiline) field.MinHeight = 105;
        return field;
    }

    private static string? OptionalText(TextBox field) => field.Text?.Trim() is { Length: > 0 } text ? text : null;
}
