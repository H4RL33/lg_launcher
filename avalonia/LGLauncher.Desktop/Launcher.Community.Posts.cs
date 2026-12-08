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
    private Control BuildCommunityPost(CommunityHubLocation location)
    {
        var hub = location with { PostId = null, Review = false, LegacyScreenshot = null };
        var header = Actions(ActionButton("Community Hub", () => OpenHub(hub), "quiet"));
        var status = CommunityStatus("Loading post…");
        var content = new StackPanel { Spacing = 14 };
        var discussion = new StackPanel { Spacing = 12 };
        var page = new StackPanel
        {
            Name = "CommunityPostPage", Spacing = 16, MaxWidth = 880,
            Children = { header, status, content, discussion }
        };
        WithCommunityPage(page, status, async (client, session, token) =>
        {
            if (location.PostId is not { } postId)
            {
                status.Text = "This post is unavailable.";
                return;
            }

            if (location.LegacyScreenshot is { } screenshot)
            {
                ShowLegacy(screenshot);
                status.IsVisible = false;
                return;
            }

            await Load();

            async Task Load()
            {
                var result = await client.CommunityCommand<CommunityDiscussion>(session, "posts", new { action = "read", postId }, token);
                token.ThrowIfCancellationRequested();
                content.Children.Clear();
                if (result.Post is { } post) ShowPost(post);
                else if (result.Review is { } review) ShowReview(review);
                else
                {
                    status.Text = "This post is unavailable.";
                    return;
                }
                ShowComments(result.Comments);
                status.IsVisible = false;
            }

            void ShowPost(CommunityPost post)
            {
                content.Children.Add(Heading(post.Title));
                content.Children.Add(PostByline(post.AuthorId, post.Username, post.CreatedAt, post.Visibility));
                if (!string.IsNullOrWhiteSpace(post.Body)) content.Children.Add(Label(post.Body));
                if (post.ImageCount > 0) content.Children.Add(BuildCommunityGallery(client, session, post, token));
                if (post.Options is { Length: > 0 } options)
                {
                    var poll = new StackPanel { Spacing = 8 };
                    var total = options.Sum(option => option.Votes);
                    for (var index = 0; index < options.Length; index++)
                    {
                        var option = options[index];
                        var choice = index;
                        if (post.ViewerVote.HasValue)
                        {
                            var percentage = total > 0 ? option.Votes / (double)total : 0;
                            var picked = post.ViewerVote == choice ? " · Your vote" : "";
                            poll.Children.Add(Label($"{option.Label} · {option.Votes:N0} ({percentage:P0}){picked}"));
                        }
                        else
                        {
                            var button = ActionButton(option.Label, () => _ = Change(poll, "posts",
                                new { action = "vote", postId, option = choice }), "quiet");
                            button.HorizontalAlignment = HorizontalAlignment.Left;
                            poll.Children.Add(button);
                        }
                    }
                    content.Children.Add(Section(post.ViewerVote.HasValue ? "Poll results" : "Vote", poll));
                }
                if (post.CanManage)
                {
                    var actions = Actions();
                    actions.Children.Add(ActionButton(post.Visibility == "public" ? "Make friends only" : "Make public", () =>
                        _ = Change(actions, "posts", new { action = "visibility", postId, visibility = OtherVisibility(post.Visibility) }), "quiet"));
                    actions.Children.Add(ActionButton("Delete post", () => _ = Delete(actions), "quiet"));
                    content.Children.Add(actions);
                }
            }

            void ShowLegacy(CommunityScreenshot screenshot)
            {
                var title = Heading("Screenshot");
                var actions = Actions(ActionButton("View screenshot", () => _ = ViewScreenshot(client, session, screenshot, token), "primary"));
                var subtitle = Label($"{CommunityByline(screenshot.Username, screenshot.CreatedAt)} · {VisibilityLabel(screenshot.Visibility)}", muted: true);
                if (screenshot.CanManage)
                {
                    actions.Children.Add(ActionButton(screenshot.Visibility == "public" ? "Make friends only" : "Make public", () =>
                        _ = UpdateLegacy(actions, screenshot, delete: false), "quiet"));
                    actions.Children.Add(ActionButton("Delete post", () => _ = UpdateLegacy(actions, screenshot, delete: true), "quiet"));
                }
                content.Children.Clear();
                content.Children.Add(title);
                content.Children.Add(subtitle);
                content.Children.Add(BuildLegacyCommunityImage(client, session, screenshot, token));
                content.Children.Add(actions);
            }

            async Task UpdateLegacy(Control actions, CommunityScreenshot screenshot, bool delete)
            {
                if (!actions.IsEnabled || token.IsCancellationRequested) return;
                actions.IsEnabled = false;
                try
                {
                    if (delete)
                    {
                        if (!await Confirm("Delete screenshot post", "The screenshot will be removed from the hub.", "Delete", destructive: true)) return;
                        token.ThrowIfCancellationRequested();
                        await client.DeleteCommunityScreenshot(session, screenshot, token);
                        if (!token.IsCancellationRequested) OpenHub(hub);
                    }
                    else
                    {
                        var visibility = OtherVisibility(screenshot.Visibility);
                        await client.SetCommunityScreenshotVisibility(session, screenshot, visibility, token);
                        if (!token.IsCancellationRequested) ShowLegacy(screenshot with { Visibility = visibility });
                    }
                }
                catch (Exception error) when (IsCommunityError(error)) { Report(error, "Could not update the screenshot."); }
                finally { actions.IsEnabled = true; }
            }

            void ShowReview(CommunityReview review)
            {
                var revision = review.Revision;
                content.Children.Add(Heading(revision.Title));
                content.Children.Add(PostByline(review.AuthorId, review.Username, revision.CreatedAt, review.Visibility));
                content.Children.Add(CommunitySurface(BuildReviewRevision(revision, includeDate: false, historical: false)));
                if (review.CurrentPlaySeconds is { } seconds)
                {
                    var updated = review.CurrentPlaytimeUpdatedAt is { } date ? $" · Updated {date.ToLocalTime():g}" : "";
                    content.Children.Add(Label($"Current playtime tracked by Loosey Launcher · {CommunityPlaytime(seconds)}{updated}", muted: true));
                }
                var actions = Actions();
                var showHistory = ActionButton("Review history", null, "quiet");
                var history = new StackPanel { Spacing = 10 };
                string? historyCursor = null;
                Click(showHistory, () => _ = LoadHistory(showHistory, history, historyCursor, cursor =>
                {
                    historyCursor = cursor;
                    showHistory.Content = "Load older revisions";
                    showHistory.IsVisible = cursor != null;
                }));
                actions.Children.Add(showHistory);
                if (review.CanManage)
                {
                    actions.Children.Add(ActionButton("Edit review", () => OpenCommunityComposer(location with { GameId = review.GameId, Review = true }), "quiet"));
                    actions.Children.Add(ActionButton("History sharing", () => _ = RedactHistory(review), "quiet"));
                    actions.Children.Add(ActionButton("Delete review", () => _ = Delete(actions, review), "quiet"));
                }
                content.Children.Add(actions);
                content.Children.Add(history);
            }

            async Task LoadHistory(Button button, StackPanel history, string? before, Action<string?> completed)
            {
                if (!button.IsEnabled || token.IsCancellationRequested) return;
                button.IsEnabled = false;
                try
                {
                    var result = await client.CommunityCommand<CommunityReviewHistory>(session, "reviews",
                        new { action = "history", reviewId = postId, before }, token);
                    token.ThrowIfCancellationRequested();
                    foreach (var revision in result.Revisions) history.Children.Add(CommunitySurface(BuildReviewRevision(revision, includeDate: true, historical: true)));
                    if (history.Children.Count == 0) history.Children.Add(Label("No revisions are available.", muted: true));
                    completed(result.NextBefore);
                }
                catch (Exception error) when (IsCommunityError(error)) { Report(error, "Could not load review history."); }
                finally { button.IsEnabled = true; }
            }

            async Task RedactHistory(CommunityReview review)
            {
                var dialog = new ModalDialog("History sharing", 505);
                var specs = CompactToggle(false);
                var source = CompactToggle(false);
                var snapshot = CompactToggle(false);
                var current = CompactToggle(false);
                dialog.Body.Children.Add(Label("Choose which fields to remove from saved revisions. Removing published current playtime also stops live sharing."));
                dialog.Body.Children.Add(PreferenceRow("System specs", specs));
                dialog.Body.Children.Add(PreferenceRow("Game source", source));
                dialog.Body.Children.Add(PreferenceRow("Playtime at review", snapshot));
                dialog.Body.Children.Add(PreferenceRow("Published current playtime", current));
                DialogActions(dialog, "Remove fields", () => dialog.Close(true));
                if (!await ShowModal(dialog) || token.IsCancellationRequested) return;
                var fields = new List<string>(4);
                if (specs.IsChecked == true) fields.Add("specs");
                if (source.IsChecked == true) fields.Add("source");
                if (snapshot.IsChecked == true) fields.Add("reviewPlaySeconds");
                if (current.IsChecked == true) fields.Add("currentPlaySeconds");
                if (fields.Count == 0) return;
                await Change(content, "reviews", new { action = "redact", reviewId = postId, fields }, () =>
                {
                    if (current.IsChecked == true) RememberReviewPlaytimeSharing(location.LocalGame, review.GameId, false);
                });
            }

            void ShowComments(CommunityComment[]? comments)
            {
                discussion.Children.Clear();
                discussion.Children.Add(Heading("Comments"));
                foreach (var comment in comments ?? [])
                {
                    discussion.Children.Add(CommunitySurface(new StackPanel
                    {
                        Spacing = 6,
                        Children = { AuthorLink(comment.AuthorId, comment.Username), Label($"{comment.CreatedAt.ToLocalTime():g}", muted: true), Label(comment.Body) }
                    }));
                }
                var commentField = CommunityTextField(null, "Comment", 4000, multiline: true);
                var send = ActionButton("Post comment", null, "primary");
                Click(send, () =>
                {
                    if (commentField.Text?.Trim() is { Length: > 0 } body)
                        _ = Change(send, "posts", new { action = "comment", postId, body });
                });
                discussion.Children.Add(commentField);
                discussion.Children.Add(Actions(send));
            }

            async Task Change(Control actions, string area, object command, Action? saved = null)
            {
                if (!actions.IsEnabled || token.IsCancellationRequested) return;
                actions.IsEnabled = false;
                try
                {
                    await client.CommunityCommand<CommunityAcknowledgement>(session, area, command, token);
                    token.ThrowIfCancellationRequested();
                    saved?.Invoke();
                    await Load();
                }
                catch (Exception error) when (IsCommunityError(error)) { Report(error, "Could not update this post."); }
                finally { actions.IsEnabled = true; }
            }

            async Task Delete(Control actions, CommunityReview? review = null)
            {
                if (!actions.IsEnabled || token.IsCancellationRequested) return;
                actions.IsEnabled = false;
                var subject = review == null ? "post" : "review";
                try
                {
                    if (!await Confirm($"Delete {subject}", $"This {subject} will be removed from the hub.", "Delete", destructive: true)) return;
                    token.ThrowIfCancellationRequested();
                    if (review == null)
                    {
                        await client.CommunityCommand<CommunityAcknowledgement>(session, "posts", new { action = "delete", postId }, token);
                    }
                    else
                    {
                        await client.CommunityCommand<CommunityAcknowledgement>(session, "reviews",
                            new { action = "delete", reviewId = review.Id }, token);
                        token.ThrowIfCancellationRequested();
                        RememberReviewPlaytimeSharing(location.LocalGame, review.GameId, false);
                    }
                    if (!token.IsCancellationRequested) OpenHub(hub);
                }
                catch (Exception error) when (IsCommunityError(error)) { Report(error, "Could not delete this post."); }
                finally { actions.IsEnabled = true; }
            }

            void Report(Exception error, string fallback)
            {
                if (token.IsCancellationRequested) return;
                status.IsVisible = true;
                status.Text = CommunityPageError(error, fallback);
            }
        });
        return page;
    }

    private Control PostByline(Guid authorId, string author, DateTimeOffset date, string visibility)
    {
        var details = Label($"{date.ToLocalTime():g} · {VisibilityLabel(visibility)}", muted: true);
        details.VerticalAlignment = VerticalAlignment.Center;
        return Actions(AuthorLink(authorId, author), details);
    }

    private Button AuthorLink(Guid authorId, string author) => ActionButton(
        string.IsNullOrWhiteSpace(author) ? "Loosey player" : author, () => OpenCommunityProfile(authorId), "quiet");

    private static string OtherVisibility(string visibility) => visibility == "public" ? "friends" : "public";

    private static string VisibilityLabel(string visibility) => visibility switch
    {
        "public" => "Public",
        "private" => "Only me",
        _ => "Friends only"
    };

    private static string ReviewVerdictLabel(string verdict) => verdict switch
    {
        "recommended" => "Recommended",
        "mixed" => "Mixed",
        "not_recommended" => "Not Recommended",
        _ => "Review"
    };

    private static string CommunityPlaytime(long seconds) => $"{seconds / 3600:N0} h {seconds / 60 % 60:N0} min";

    private static Control BuildReviewRevision(CommunityReviewRevision revision, bool includeDate, bool historical)
    {
        var panel = new StackPanel { Spacing = 8 };
        if (includeDate)
        {
            panel.Children.Add(Heading(revision.Title));
            panel.Children.Add(Label($"{revision.CreatedAt.ToLocalTime():g}", muted: true));
        }
        panel.Children.Add(Heading(ReviewVerdictLabel(revision.Verdict)));
        panel.Children.Add(Label(revision.Body));
        if (!string.IsNullOrWhiteSpace(revision.Specs)) panel.Children.Add(Label($"System specs · {revision.Specs}", muted: true));
        if (!string.IsNullOrWhiteSpace(revision.Source)) panel.Children.Add(Label($"Game source · {revision.Source}", muted: true));
        if (revision.ReviewPlaySeconds is { } played)
            panel.Children.Add(Label($"Playtime at review tracked by Loosey Launcher · {CommunityPlaytime(played)}", muted: true));
        if (historical && revision.CurrentPlaySeconds is { } shared)
            panel.Children.Add(Label($"Published current playtime at this revision · {CommunityPlaytime(shared)}", muted: true));
        return panel;
    }

    private Control BuildCommunityGallery(SocialAccountsClient client, SocialSession session, CommunityPost post,
        CancellationToken pageToken, bool thumbnailOnly = false)
    {
        const int thumbnailDecodeWidth = 768;
        var image = thumbnailOnly
            ? new CommunityThumbnail { Stretch = Stretch.UniformToFill }
            : new Image { Stretch = Stretch.Uniform, MaxHeight = 515 };
        AutomationProperties.SetName(image, thumbnailOnly ? "Post thumbnail" : "Shared post image");
        var status = CommunityStatus(thumbnailOnly ? "" : "Loading image…");
        status.IsVisible = !thumbnailOnly;
        var gallery = new StackPanel { Spacing = 8, Children = { image, status } };
        var index = 0;
        var previous = CommunityGalleryArrow("Previous image", "LG.Icon.ChevronLeft");
        var next = CommunityGalleryArrow("Next image", "LG.Icon.Chevron");
        var generation = 0;
        var attached = false;
        Bitmap? bitmap = null;
        Click(previous, () => _ = Show(index - 1));
        Click(next, () => _ = Show(index + 1));
        if (!thumbnailOnly && post.ImageCount > 1) gallery.Children.Add(Actions(previous, next));
        gallery.AttachedToVisualTree += (_, _) =>
        {
            attached = true;
            _ = Show(index);
        };
        gallery.DetachedFromVisualTree += (_, _) =>
        {
            attached = false;
            generation++;
            image.Source = null;
            bitmap?.Dispose();
            bitmap = null;
        };
        return gallery;

        async Task Show(int requested)
        {
            if (!attached || pageToken.IsCancellationRequested || requested < 0 || requested >= post.ImageCount) return;
            index = requested;
            var request = ++generation;
            previous.IsEnabled = index > 0;
            next.IsEnabled = index + 1 < post.ImageCount;
            if (!thumbnailOnly) status.Text = $"Image {index + 1} of {post.ImageCount} · Loading…";
            try
            {
                var media = await client.CommunityCommand<CommunityMedia>(session, "posts",
                    new { action = "media", postId = post.Id, index = requested }, pageToken);
                if (request != generation || pageToken.IsCancellationRequested) return;
                var bytes = Convert.FromBase64String(media.Data);
                var hdr = media.MediaType == SocialAccountsClient.JpegXrMediaType;
                if (hdr && !OperatingSystem.IsWindows())
                {
                    image.IsVisible = !thumbnailOnly;
                    status.Text = "This image uses HDR JPEG XR.";
                    return;
                }
                var png = await Task.Run(() => hdr
                    ? WindowsCaptureEncoder.CreateSdrPreview(bytes, thumbnailOnly ? thumbnailDecodeWidth : 1440, pageToken)
                    : CommunityScreenshotImage.AvifPreview(bytes), pageToken);
                if (request != generation || pageToken.IsCancellationRequested) return;
                using var stream = new MemoryStream(png, writable: false);
                var replacement = thumbnailOnly ? Bitmap.DecodeToWidth(stream, thumbnailDecodeWidth) : new Bitmap(stream);
                image.Source = replacement;
                image.IsVisible = true;
                bitmap?.Dispose();
                bitmap = replacement;
                status.Text = thumbnailOnly ? "" : $"Image {index + 1} of {post.ImageCount}{(hdr ? " · SDR preview" : "")}";
            }
            catch (Exception error) when (IsCommunityError(error) || error is FormatException)
            {
                if (request == generation && !pageToken.IsCancellationRequested)
                {
                    if (thumbnailOnly) image.IsVisible = false;
                    status.Text = thumbnailOnly ? "" : CommunityPageError(error, "Could not load this image.");
                }
            }
        }
    }

    private sealed class CommunityThumbnail : Image
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            // The preview's crop box follows the card width, independent of the source image aspect ratio.
            var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 320;
            return new Size(width, Math.Min(availableSize.Height, width * 9 / 16));
        }

        protected override Size ArrangeOverride(Size finalSize) => finalSize;
    }

    private static Control BuildLegacyCommunityImage(SocialAccountsClient client, SocialSession session,
        CommunityScreenshot screenshot, CancellationToken token)
    {
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 515 };
        AutomationProperties.SetName(image, "Shared screenshot preview");
        var status = CommunityStatus("Loading image…");
        var preview = new StackPanel { Spacing = 8, Children = { image, status } };
        Bitmap? bitmap = null;
        var attached = false;
        preview.AttachedToVisualTree += async (_, _) =>
        {
            attached = true;
            try
            {
                var hdr = screenshot.MediaType == SocialAccountsClient.JpegXrMediaType;
                if (hdr && !OperatingSystem.IsWindows())
                {
                    status.Text = "This image uses HDR JPEG XR.";
                    return;
                }
                var bytes = await client.GetCommunityScreenshotImage(session, screenshot, token);
                var png = await Task.Run(() => hdr ? WindowsCaptureEncoder.CreateSdrPreview(bytes, 1440, token) :
                    CommunityScreenshotImage.AvifPreview(bytes), token);
                if (!attached || token.IsCancellationRequested) return;
                using var stream = new MemoryStream(png, writable: false);
                image.Source = bitmap = new Bitmap(stream);
                status.Text = "HDR screenshot shown as an SDR preview.";
                status.IsVisible = hdr;
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (attached && !token.IsCancellationRequested) status.Text = CommunityPageError(error, "Could not load the screenshot.");
            }
        };
        preview.DetachedFromVisualTree += (_, _) =>
        {
            attached = false;
            image.Source = null;
            bitmap?.Dispose();
            bitmap = null;
        };
        return preview;
    }

    private Button CommunityGalleryArrow(string name, string icon)
    {
        var button = new Button { Classes = { "lg" }, Content = Symbol(icon, 16), Width = 30, MinHeight = 30, Padding = new Thickness(0) };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }
}
