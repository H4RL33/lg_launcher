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
        var status = CommunityStatus("Loading post…");
        var content = new StackPanel { Spacing = 14 };
        var discussion = new StackPanel { Spacing = 12 };
        var page = new StackPanel
        {
            Name = "CommunityPostPage", Spacing = 16,
            Children = { status, content, discussion }
        };
        WithCommunityPage(page, status, async (client, session, token) =>
        {
            var authorAvatar = CreateCommunityAuthorAvatars(client, session, token);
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
                PageTitle.Text = post.Title;
                content.Children.Add(PostByline(post.AuthorId, post.Username, post.CreatedAt, post.Visibility, authorAvatar));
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
                var actions = Actions(CommunityShareButton(client, session, post.Id, review: false, token));
                if (post.CanManage)
                {
                    actions.Children.Add(ActionButton(post.Visibility == "public" ? "Make friends only" : "Make public", () =>
                        _ = Change(actions, "posts", new { action = "visibility", postId, visibility = OtherVisibility(post.Visibility) }), "quiet"));
                    actions.Children.Add(ActionButton("Delete post", () => _ = Delete(actions), "quiet"));
                }
                content.Children.Add(actions);
            }

            void ShowLegacy(CommunityScreenshot screenshot)
            {
                PageTitle.Text = "Screenshot";
                var actions = Actions(ActionButton("View screenshot", () => _ = ViewScreenshot(client, session, screenshot, token), "primary"));
                var subtitle = Label($"{CommunityByline(screenshot.Username, screenshot.CreatedAt)} · {VisibilityLabel(screenshot.Visibility)}", muted: true);
                if (screenshot.CanManage)
                {
                    actions.Children.Add(ActionButton(screenshot.Visibility == "public" ? "Make friends only" : "Make public", () =>
                        _ = UpdateLegacy(actions, screenshot, delete: false), "quiet"));
                    actions.Children.Add(ActionButton("Delete post", () => _ = UpdateLegacy(actions, screenshot, delete: true), "quiet"));
                }
                content.Children.Clear();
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
                PageTitle.Text = revision.Title;
                var reviewBody = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        PostByline(review.AuthorId, review.Username, revision.CreatedAt, review.Visibility, authorAvatar),
                        CommunityVerdictBadge(revision.Verdict),
                        Label(revision.Body)
                    }
                };
                var details = new StackPanel { Spacing = 10 };
                AddReviewRevisionDetails(details, revision);
                if (review.CurrentPlaySeconds is { } seconds)
                {
                    var updated = review.CurrentPlaytimeUpdatedAt is { } date ? $"\nUpdated {date.ToLocalTime():g}" : "";
                    details.Children.Add(ReviewDetail("Current playtime", $"{CommunityPlaytime(seconds)}{updated}"));
                }
                if (details.Children.Count == 0) details.Children.Add(Label("No specs or playtime shared.", muted: true));
                details.Children.Insert(0, Heading("Specs & playtime"));

                var showHistory = ActionButton("Show revisions", null, "quiet");
                var history = new StackPanel { Spacing = 10 };
                var historyPanel = new StackPanel { Spacing = 8, Children = { Heading("Revision history"), history, showHistory } };
                string? historyCursor = null;
                Click(showHistory, () => _ = LoadHistory(showHistory, history, historyCursor, cursor =>
                {
                    historyCursor = cursor;
                    showHistory.Content = "Load older revisions";
                    showHistory.IsVisible = cursor != null;
                }));
                var reviewActions = Actions(CommunityShareButton(client, session, review.Id, review: true, token));
                if (review.CanManage)
                {
                    reviewActions.Children.Add(ActionButton("Edit review",
                        () => OpenCommunityComposer(location with { GameId = review.GameId, Review = true }), "quiet"));
                    reviewActions.Children.Add(ActionButton("Delete review", () => _ = Delete(reviewActions, review), "quiet"));
                    historyPanel.Children.Add(ActionButton("History sharing", () => _ = RedactHistory(review), "quiet"));
                }
                reviewBody.Children.Add(reviewActions);
                content.Children.Add(BuildCommunityReviewLayout(reviewBody, details, historyPanel));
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
                    foreach (var revision in result.Revisions) history.Children.Add(BuildReviewHistoryEntry(revision));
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

    private Control PostByline(Guid authorId, string author, DateTimeOffset date, string visibility,
        Func<Guid, string, SocialAvatarView> authorAvatar)
    {
        var details = Label($"{date.ToLocalTime():g} · {VisibilityLabel(visibility)}", muted: true);
        details.VerticalAlignment = VerticalAlignment.Center;
        return Actions(AuthorLink(authorId, author, authorAvatar(authorId, author)), details);
    }

    private Button AuthorLink(Guid authorId, string author, SocialAvatarView? avatar = null)
    {
        var name = string.IsNullOrWhiteSpace(author) ? "Loosey player" : author;
        var button = ActionButton(name, () => OpenCommunityProfile(authorId), "quiet");
        if (avatar == null) return button;
        AutomationProperties.SetName(button, name);
        var username = Label(name);
        username.VerticalAlignment = VerticalAlignment.Center;
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Children = { avatar, username }
        };
        return button;
    }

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

    private Control BuildCommunityReviewLayout(Control review, Control details, Control history)
    {
        var reviewPanel = CommunitySurface(review);
        reviewPanel.Name = "CommunityReviewBody";
        reviewPanel.VerticalAlignment = VerticalAlignment.Top;
        var detailsPanel = CommunitySurface(details);
        detailsPanel.Name = "CommunityReviewDetails";
        var historyPanel = CommunitySurface(history);
        historyPanel.Name = "CommunityReviewHistory";
        var sidebar = new StackPanel { Spacing = 14, Children = { detailsPanel, historyPanel } };
        var layout = new Grid
        {
            Name = "CommunityReviewLayout", ColumnSpacing = 16, RowSpacing = 14,
            Children = { reviewPanel, sidebar }
        };
        ArrangePanels(0);
        layout.SizeChanged += (_, args) => ArrangePanels(args.NewSize.Width);
        return layout;

        void ArrangePanels(double width)
        {
            var sideBySide = width >= 740;
            if (sideBySide == (layout.ColumnDefinitions.Count == 2) && layout.RowDefinitions.Count != 0) return;
            layout.ColumnDefinitions = ColumnDefinitions.Parse(sideBySide ? "*,320" : "*");
            layout.RowDefinitions = RowDefinitions.Parse(sideBySide ? "Auto" : "Auto,Auto");
            Grid.SetColumn(sidebar, sideBySide ? 1 : 0);
            Grid.SetRow(sidebar, sideBySide ? 0 : 1);
        }
    }

    private Control BuildReviewHistoryEntry(CommunityReviewRevision revision)
    {
        var date = $"{revision.CreatedAt.ToLocalTime():g}";
        var title = Label(revision.Title);
        title.FontWeight = FontWeight.SemiBold;
        var summary = new StackPanel { Spacing = 2, Children = { title, Label(date, muted: true) } };
        var chevron = Symbol("LG.Icon.Chevron");
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var collapsedIcon = chevron.Data;
        var expandedIcon = Symbol("LG.Icon.ChevronDown").Data;
        Grid.SetColumn(chevron, 1);
        var button = ActionButton(revision.Title, null, "quiet");
        button.Name = "CommunityReviewRevision";
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            ColumnSpacing = 8, Children = { summary, chevron }
        };
        AutomationProperties.SetName(button, $"Show revision {revision.Title}, {date}");
        var snapshot = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(10, 0), IsVisible = false,
            Children = { CommunityVerdictBadge(revision.Verdict), Label(revision.Body) }
        };
        AddReviewRevisionDetails(snapshot, revision);
        if (revision.CurrentPlaySeconds is { } shared)
            snapshot.Children.Add(ReviewDetail("Published current playtime at this revision", CommunityPlaytime(shared)));
        Click(button, () =>
        {
            snapshot.IsVisible = !snapshot.IsVisible;
            chevron.Data = snapshot.IsVisible ? expandedIcon : collapsedIcon;
            AutomationProperties.SetName(button, $"{(snapshot.IsVisible ? "Hide" : "Show")} revision {revision.Title}, {date}");
        });
        return new StackPanel { Spacing = 6, Children = { button, snapshot } };
    }

    private static void AddReviewRevisionDetails(StackPanel panel, CommunityReviewRevision revision)
    {
        if (!string.IsNullOrWhiteSpace(revision.Specs)) panel.Children.Add(ReviewDetail("System specs", revision.Specs));
        if (!string.IsNullOrWhiteSpace(revision.Source)) panel.Children.Add(ReviewDetail("Game source", revision.Source));
        if (revision.ReviewPlaySeconds is { } played)
            panel.Children.Add(ReviewDetail("Playtime at review", CommunityPlaytime(played)));
    }

    private static StackPanel ReviewDetail(string label, string value) => new()
    {
        Spacing = 2, Children = { Label(label, muted: true), Label(value) }
    };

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
