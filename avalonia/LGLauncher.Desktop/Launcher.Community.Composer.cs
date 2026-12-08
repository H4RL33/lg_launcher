using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Automation;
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
    private const string StaleReviewMessage = "Your review changed after you opened it. Reload the latest version before saving again.";

    private Control BuildCommunityComposer(CommunityHubLocation location, ModalDialog dialog, Action<CommunityHubLocation> published,
        Func<bool, CancellationToken, Task<string[]>>? pickImages = null, Func<CancellationToken, Task<string?>>? detectSystemSpecs = null)
    {
        pickImages ??= PickCommunityImages;
        detectSystemSpecs ??= ReviewSystemSpecs.DetectAsync;
        var status = CommunityStatus("Loading composer…");
        var form = new StackPanel { Name = "CommunityComposerForm", Spacing = 14 };
        var page = new StackPanel
        {
            Name = "CommunityComposerPage", Spacing = 16,
            Children = { status, form }
        };
        WithCommunityPage(page, status, async (client, session, token) =>
        {
            var game = await ResolveCommunityGame(client, session, location, token);
            token.ThrowIfCancellationRequested();
            if (game == null)
            {
                status.Text = "Link this game to the catalogue before posting.";
                dialog.Footer.Children.Add(ActionButton("Close", () => dialog.Close(), "quiet"));
                return;
            }

            var hub = location with { GameId = game.Id, PostId = null, Review = false, LegacyScreenshot = null };
            var mode = location.Review ? "review" : "text";
            var title = CommunityTextField(null, "Title", 160);
            var body = CommunityTextField(null, "Post text", 8_000, multiline: true);
            var source = CommunityTextField(null, "Game source", 120);
            var shareSpecs = CompactToggle(false);
            AutomationProperties.SetName(shareSpecs, "Share system specs");
            var specsPreview = Label("", muted: true);
            specsPreview.Name = "CommunityReviewSpecsPreview";
            var specsStatus = CommunityStatus("");
            var detectSpecs = ActionButton("Detect current specs", null, "quiet");
            var specsDetails = new StackPanel { Spacing = 6, Children = { specsPreview, specsStatus, Actions(detectSpecs) } };
            var shareSnapshot = CompactToggle(false);
            var shareCurrent = CompactToggle(false);
            var playtime = Label("", muted: true);
            var optionRows = new StackPanel { Spacing = 7 };
            var options = new List<TextBox>();
            var optionErrors = new List<Action<string?>>();
            var optionAdd = ActionButton("Add answer", null, "quiet");
            var mediaRows = new StackPanel { Spacing = 8 };
            var thumbnail = new MediaFileField("Thumbnail (optional)", "No image selected", false, null, null, PickThumbnail);
            var galleryPaths = new List<string>(CommunityAttachmentCount);
            var galleryAttachments = new StackPanel { Name = "CommunityGalleryAttachments", Spacing = 5 };
            var galleryAdd = ActionButton("Add images…", null, "quiet");
            AutomationProperties.SetName(galleryAdd, "Add gallery images");
            var galleryStatus = CommunityStatus("");
            var gallery = new StackPanel { Spacing = 8, Children = { Actions(galleryAdd), galleryStatus, galleryAttachments } };
            var galleryField = new StackPanel();
            var titleValidation = ComposerValidation(title, title);
            var bodyValidation = ComposerValidation(body, body);
            var galleryValidation = ComposerValidation(gallery, galleryAdd);
            var preserveHdr = CompactToggle(false);
            var reviewFields = new StackPanel { Spacing = 12 };
            var visibilityField = new StackPanel { Spacing = 5 };
            var verdictField = new StackPanel { Spacing = 5 };
            var reload = ActionButton("Reload latest review", null, "quiet");
            var publish = ActionButton("Publish post", null, "primary");
            var cancel = ActionButton("Cancel", () => dialog.Close(), "quiet");
            var gameTitle = Label(game.Title, muted: true);
            var audience = "friends";
            var verdict = "recommended";
            var reviewLoaded = false;
            var reviewNeedsReload = false;
            var pickingGalleryImages = false;
            string? reviewSpecs = null;
            CancellationTokenSource? specsRequest = null;
            CommunityReview? current = null;
            Guid requestId = Guid.NewGuid();
            string? requestSignature = null;
            (string? Title, string? Body) postDraft = default;
            (string? Title, string? Body) reviewDraft = default;

            Click(reload, () => _ = ReloadReview());
            Click(publish, () => _ = Publish());
            Click(optionAdd, AddOption);
            Click(galleryAdd, () => _ = AddGalleryImages());
            Click(detectSpecs, () => _ = DetectSpecs());
            shareSpecs.IsCheckedChanged += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                if (shareSpecs.IsChecked == true && reviewSpecs == null) _ = DetectSpecs();
                else
                {
                    if (shareSpecs.IsChecked != true) CancelSpecsDetection();
                    UpdateSpecsPreview();
                }
            };
            title.TextChanged += (_, _) => titleValidation.SetError(null);
            body.TextChanged += (_, _) => bodyValidation.SetError(null);
            var modePicker = BuildChoicePicker("Post type", new[] { "text", "gallery", "poll", "review" }, mode,
                value => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value), value =>
                {
                    if ((mode == "review") != (value == "review"))
                    {
                        if (mode == "review") reviewDraft = (title.Text, body.Text);
                        else postDraft = (title.Text, body.Text);
                        (title.Text, body.Text) = value == "review" ? reviewDraft : postDraft;
                    }
                    if (value != "review") CancelSpecsDetection();
                    mode = value;
                    _ = ShowMode();
                    return true;
                });
            form.Children.Add(gameTitle);
            if (location.PostId == null) Field(form, "Post type", modePicker);
            Field(form, "Title", titleValidation.View);
            Field(form, "Text", bodyValidation.View);
            form.Children.Add(mediaRows);
            form.Children.Add(optionRows);
            form.Children.Add(reviewFields);
            form.Children.Add(visibilityField);
            dialog.Footer.Children.Add(reload);
            dialog.Footer.Children.Add(cancel);
            dialog.Footer.Children.Add(publish);
            mediaRows.Children.Add(thumbnail);
            Field(galleryField, "Gallery images", galleryValidation.View);
            mediaRows.Children.Add(galleryField);
            if (OperatingSystem.IsWindows())
                mediaRows.Children.Add(PreferenceRow("Preserve HDR in JPEG XR images", preserveHdr));
            RenderGalleryAttachments();
            AddOption();
            AddOption();
            reviewFields.Children.Add(verdictField);
            reviewFields.Children.Add(PreferenceRow("Share system specs", shareSpecs));
            reviewFields.Children.Add(specsDetails);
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
                    publish.Content = isReview ? current == null ? "Publish review" : "Save review" : "Publish post";
                    reviewFields.IsVisible = isReview;
                    optionRows.IsVisible = mode == "poll";
                    mediaRows.IsVisible = mode is "text" or "gallery";
                    thumbnail.IsVisible = mode == "text";
                    galleryField.IsVisible = mode == "gallery";
                    reload.IsVisible = isReview && reviewNeedsReload;
                    shareSnapshot.IsEnabled = location.LocalGame != null || current?.Revision.ReviewPlaySeconds != null;
                    shareCurrent.IsEnabled = location.LocalGame != null || current?.ShareCurrentPlaytime == true;
                    playtime.Text = location.LocalGame is { } local
                        ? $"Playtime tracked by Loosey Launcher · {CommunityPlaytime(CommunityPlaytime(local))}"
                        : "Open the hub from a local library game to share its tracked playtime.";
                    status.Text = reload.IsVisible ? StaleReviewMessage : "";
                    status.IsVisible = reload.IsVisible;
                    ClearValidation();
                    UpdateSpecsPreview();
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
                    UpdatePublishEnabled();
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
                reviewNeedsReload = false;
                if (current is not { CanManage: true } existing) return;
                title.Text = existing.Revision.Title;
                body.Text = existing.Revision.Body;
                reviewSpecs = existing.Revision.Specs;
                shareSpecs.IsChecked = !string.IsNullOrWhiteSpace(reviewSpecs);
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

            async Task DetectSpecs()
            {
                if (mode != "review" || shareSpecs.IsChecked != true || specsRequest != null || token.IsCancellationRequested) return;
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                specsRequest = request;
                publish.IsEnabled = false;
                UpdateSpecsPreview("Detecting system specs…");
                string? message = null;
                try
                {
                    var detected = await detectSystemSpecs(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (!string.IsNullOrWhiteSpace(detected) && Encoding.UTF8.GetByteCount(detected) <= 2048)
                        reviewSpecs = detected;
                    else
                        message = SpecsUnavailable();
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                catch (Exception error) when (IsCommunityError(error))
                {
                    message = SpecsUnavailable();
                }
                finally
                {
                    if (ReferenceEquals(specsRequest, request))
                    {
                        specsRequest = null;
                        if (!token.IsCancellationRequested)
                        {
                            UpdateSpecsPreview(message);
                            UpdatePublishEnabled();
                        }
                    }
                }

                string SpecsUnavailable() => reviewSpecs == null
                    ? "System specs could not be detected. You can publish without them."
                    : "Could not detect new system specs. Your previous specs will be used.";
            }

            void CancelSpecsDetection()
            {
                var request = specsRequest;
                specsRequest = null;
                request?.Cancel();
                UpdatePublishEnabled();
            }

            void UpdateSpecsPreview(string? message = null)
            {
                var sharing = shareSpecs.IsChecked == true;
                specsDetails.IsVisible = sharing;
                specsPreview.Text = reviewSpecs;
                specsPreview.IsVisible = !string.IsNullOrWhiteSpace(reviewSpecs);
                specsStatus.Text = message;
                specsStatus.IsVisible = message != null;
                detectSpecs.IsEnabled = specsRequest == null;
            }

            void UpdatePublishEnabled() => publish.IsEnabled = !pickingGalleryImages &&
                (mode != "review" || (reviewLoaded && !reviewNeedsReload && specsRequest == null));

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
                var validation = ComposerValidation(option, option);
                optionErrors.Add(validation.SetError);
                option.TextChanged += (_, _) => ClearOptionErrors();
                optionRows.Children.Remove(optionAdd);
                Field(optionRows, $"Answer {options.Count}", validation.View);
                optionRows.Children.Add(optionAdd);
                optionAdd.IsEnabled = options.Count < 6;
            }

            async Task<string?> PickThumbnail()
            {
                try
                {
                    var paths = await pickImages(false, token);
                    return token.IsCancellationRequested ? null : paths.FirstOrDefault();
                }
                catch (Exception error) when (IsCommunityError(error))
                {
                    if (!token.IsCancellationRequested)
                    {
                        status.Text = CommunityPageError(error, "Could not open the image picker.");
                        status.IsVisible = true;
                    }
                    return null;
                }
            }

            async Task AddGalleryImages()
            {
                if (!galleryAdd.IsEnabled || token.IsCancellationRequested) return;
                pickingGalleryImages = true;
                galleryAdd.IsEnabled = false;
                UpdatePublishEnabled();
                string? message = null;
                try
                {
                    var selected = await pickImages(true, token);
                    if (token.IsCancellationRequested) return;
                    var remaining = CommunityAttachmentCount - galleryPaths.Count;
                    galleryPaths.AddRange(selected.Take(remaining));
                    if (galleryPaths.Count != 0) galleryValidation.SetError(null);
                    if (selected.Length > remaining)
                        message = $"The gallery is full. {selected.Length - remaining} more {(selected.Length - remaining == 1 ? "image was" : "images were")} left out.";
                }
                catch (Exception error) when (IsCommunityError(error))
                {
                    message = CommunityPageError(error, "Could not open the image picker.");
                }
                finally
                {
                    pickingGalleryImages = false;
                    if (!token.IsCancellationRequested)
                    {
                        RenderGalleryAttachments(message);
                        UpdatePublishEnabled();
                    }
                }
            }

            void RenderGalleryAttachments(string? message = null)
            {
                galleryAdd.IsEnabled = galleryPaths.Count < CommunityAttachmentCount;
                galleryStatus.Text = $"{galleryPaths.Count} of {CommunityAttachmentCount} images added · Up to 1 MB per image after processing.";
                if (message != null) galleryStatus.Text += $"\n{message}";
                galleryAttachments.Children.Clear();
                for (var index = 0; index < galleryPaths.Count; index++)
                {
                    var position = index;
                    var fileName = Path.GetFileName(galleryPaths[position]);
                    var name = Label(fileName);
                    name.VerticalAlignment = VerticalAlignment.Center;
                    var remove = ActionButton("Remove", () =>
                    {
                        galleryPaths.RemoveAt(position);
                        RenderGalleryAttachments();
                        galleryAdd.Focus();
                    }, "quiet");
                    AutomationProperties.SetName(remove, $"Remove {fileName}");
                    Grid.SetColumn(remove, 1);
                    galleryAttachments.Children.Add(new Grid
                    {
                        ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 8, Children = { name, remove }
                    });
                }
            }

            async Task Publish()
            {
                if (!form.IsEnabled || !publish.IsEnabled || pickingGalleryImages || token.IsCancellationRequested) return;
                var titleText = title.Text?.Trim() ?? "";
                var bodyText = body.Text?.Trim() ?? "";
                var answers = options.Select(option => option.Text?.Trim() ?? "").Where(value => value.Length > 0).ToArray();
                string[] paths = mode switch
                {
                    "gallery" => galleryPaths.ToArray(),
                    "text" when thumbnail.SelectedPath is { } path => [path],
                    _ => []
                };
                status.IsVisible = true;
                if (!ValidateFields(titleText, bodyText, answers, paths.Length)) return;
                var isReview = mode == "review";
                if (isReview && Encoding.UTF8.GetByteCount(source.Text ?? "") > 320)
                {
                    status.Text = "Shorten the game source before publishing.";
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
                            verdict, visibility = audience, specs = shareSpecs.IsChecked == true ? reviewSpecs : null,
                            gameSource = OptionalText(source), reviewPlaySeconds,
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
                    if (!token.IsCancellationRequested) published(hub with { PostId = postId, Review = mode == "review" });
                }
                catch (SocialAccountException error) when (error.Status == HttpStatusCode.PreconditionFailed)
                {
                    if (token.IsCancellationRequested) return;
                    status.Text = StaleReviewMessage;
                    reviewNeedsReload = true;
                    reload.IsVisible = true;
                    UpdatePublishEnabled();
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

            bool ValidateFields(string titleText, string bodyText, string[] answers, int imageCount)
            {
                var isReview = mode == "review";
                Control? firstInvalid = null;
                var titleError = titleText.Length == 0 ? "Enter a title." :
                    Encoding.UTF8.GetByteCount(titleText) > (isReview ? 320 : 512) ? "Shorten the title." : null;
                var bodyError = bodyText.Length == 0 && mode is "text" or "review"
                    ? isReview ? "Enter the review text." : "Enter the post text."
                    : Encoding.UTF8.GetByteCount(bodyText) > (isReview ? 16_000 : 16_384) ? "Shorten the text." : null;
                Check(title, titleValidation.SetError, titleError);
                Check(body, bodyValidation.SetError, bodyError);
                Check(galleryAdd, galleryValidation.SetError, mode == "gallery" && imageCount == 0 ? "Add at least one image." : null);
                if (mode == "poll")
                {
                    var duplicates = answers.GroupBy(answer => answer, StringComparer.OrdinalIgnoreCase)
                        .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var missing = Math.Max(0, 2 - answers.Length);
                    for (var index = 0; index < options.Count; index++)
                    {
                        var value = OptionalText(options[index]);
                        string? error = null;
                        if (value == null && missing > 0)
                        {
                            error = "Enter an answer. At least two are required.";
                            missing--;
                        }
                        else if (value != null)
                        {
                            if (duplicates.Contains(value)) error = "Enter a different answer.";
                            else if (Encoding.UTF8.GetByteCount(value) > 160) error = "Shorten this answer.";
                        }
                        Check(options[index], optionErrors[index], error);
                    }
                }
                if (firstInvalid == null) return true;
                status.IsVisible = false;
                firstInvalid.Focus();
                firstInvalid.BringIntoView();
                return false;

                void Check(Control control, Action<string?> setError, string? message)
                {
                    setError(message);
                    if (message != null) firstInvalid ??= control;
                }
            }

            void ClearValidation()
            {
                titleValidation.SetError(null);
                bodyValidation.SetError(null);
                galleryValidation.SetError(null);
                ClearOptionErrors();
            }

            void ClearOptionErrors()
            {
                foreach (var setError in optionErrors) setError(null);
            }
        });
        return page;
    }

    private (StackPanel View, Action<string?> SetError) ComposerValidation(Control content, Control target)
    {
        var outline = new Border
        {
            Name = "CommunityInvalidOutline", BorderThickness = new Thickness(2), IsVisible = false, IsHitTestVisible = false
        };
        outline.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Error"));
        outline.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.ControlRadius"));
        var error = CommunityStatus("");
        error.Classes.Remove("lg-muted");
        error.IsVisible = false;
        error.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Error"));
        var field = new Grid { Children = { content, outline } };
        return (new StackPanel { Spacing = 5, Children = { field, error } }, SetError);

        void SetError(string? message)
        {
            outline.IsVisible = error.IsVisible = message != null;
            error.Text = message;
            AutomationProperties.SetHelpText(target, message);
        }
    }

    private async Task<string[]> PickCommunityImages(bool multiple, CancellationToken token)
    {
        var patterns = OperatingSystem.IsWindows() ? new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.jxr" } :
            ["*.png", "*.jpg", "*.jpeg", "*.webp"];
        var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = multiple ? "Add gallery images" : "Select a thumbnail", AllowMultiple = multiple,
            FileTypeFilter = [new FilePickerFileType("Post images") { Patterns = patterns }]
        });
        token.ThrowIfCancellationRequested();
        return result.Where(file => file.Path.IsFile).Select(file => file.Path.LocalPath).ToArray();
    }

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
