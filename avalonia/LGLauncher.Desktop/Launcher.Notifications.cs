using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const string NotificationFlyoutTitle = "Notifications";
    private readonly LauncherNotifications _notifications;
    private WindowsNotifications? _windowsNotifications;
    private bool _notificationHistoryAfterModal;
    private LauncherNotification? _sharedPostAfterModal;

    private void InitializeNotifications()
    {
        var bell = Symbol("LG.Icon.Info", 17);
        bell.Data = LucideIconCatalog.Find("bell")?.Geometry ?? bell.Data;
        NotificationIcon.Content = bell;
        Click(OpenNotifications, () => ToggleFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory));
        RefreshNotificationCount();
        DialogHost.PropertyChanged += (_, args) =>
        {
            if (args.Property != IsVisibleProperty || DialogHost.IsVisible ||
                (!_notificationHistoryAfterModal && _sharedPostAfterModal == null))
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (DialogHost.HasModal)
                    return;
                if (_sharedPostAfterModal is { } post)
                {
                    _sharedPostAfterModal = null;
                    OpenNotification(post);
                }
                else if (_notificationHistoryAfterModal)
                {
                    _notificationHistoryAfterModal = false;
                    OpenFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory);
                }
            });
        };

        if (OperatingSystem.IsWindows() && !_verification)
            _windowsNotifications = new WindowsNotifications(this);
    }

    private void OpenNotificationHistoryFromWindows()
    {
        if (_closed) return;
        RestoreWindow();
        if (DialogHost.HasModal)
        {
            _sharedPostAfterModal = null;
            _notificationHistoryAfterModal = true;
            return;
        }
        OpenFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory);
    }

    private void RefreshNotifications()
    {
        RefreshNotificationCount();
        RefreshFooterFlyout(OpenNotifications);
    }

    private void RefreshNotificationCount()
    {
        var unread = _notifications.Items.Count(item => !item.Read && item.IsVisibleTo(SocialNotificationRecipient));
        NotificationCount.Text = unread == 0 ? "" : unread.ToString();
        NotificationCount.IsVisible = unread > 0;
        var name = unread == 0 ? NotificationFlyoutTitle : $"{NotificationFlyoutTitle}, {unread} unread";
        AutomationProperties.SetName(OpenNotifications, name);
        ToolTip.SetTip(OpenNotifications, name);
    }

    private bool RecordNotifications(IEnumerable<LauncherNotification> candidates, Guid? feed = null, string[]? observed = null)
    {
        if (_closed) return false;
        try
        {
            var added = _notifications.Add(candidates, feed, observed);
            if (added.Count == 0) return true;
            RefreshNotifications();
            if (_windowsNotifications is not { } windows) return true;
            var recipientSession = _socialSession;
            Func<bool>? canShow = added.Any(item => item.IsSocial)
                ? () => ReferenceEquals(_socialSession, recipientSession) && added.All(item => item.IsVisibleTo(SocialNotificationRecipient))
                : null;
            if (added.Count == 1)
            {
                var item = added[0];
                windows.Notify(item.Title, item.Detail, () => OpenNotification(item, restore: true), canShow);
            }
            else
            {
                windows.Notify("New launcher notifications", $"You have {added.Count} new notifications.",
                    OpenNotificationHistoryFromWindows, canShow);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Status("Could not save notification history.");
            return false;
        }
    }

    private void RecordNewDiscoveries(IReadOnlyList<Discovery> previous)
    {
        if (_verification) return;
        var paths = previous.Select(discovery => discovery.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RecordNotifications(_discoveries.Where(discovery => !paths.Contains(discovery.Path)).Select(discovery =>
            new LauncherNotification(LauncherNotificationKind.Discovery,
                LauncherNotifications.Key(LauncherNotificationKind.Discovery, discovery.Path.ToUpperInvariant()),
                "New game to review", discovery.Title)));
    }

    private void RecordCompletedTransfers(IEnumerable<WebTransfer> transfers, HashSet<WebTransfer> notified)
    {
        if (_verification) return;
        var completed = transfers.Where(transfer => transfer.Snapshot.OutputPath != null && !notified.Contains(transfer)).ToArray();
        if (RecordNotifications(completed.Select(transfer =>
        {
            var snapshot = transfer.Snapshot;
            return new LauncherNotification(LauncherNotificationKind.Transfer,
                LauncherNotifications.Key(LauncherNotificationKind.Transfer, transfer.Id),
                "Download complete", snapshot.Name, snapshot.OutputPath);
        }))) notified.UnionWith(completed);
        notified.IntersectWith(transfers);
    }

    private async Task RecordNewRssArticles(RssSubscription source, RssSnapshot? previous, RssSnapshot current,
        CancellationToken token)
    {
        if (_verification || _closed) return;
        var feedTitle = RssName(source, current);
        var recorded = _notifications.ObservedRss(source.Id);
        var gameTitles = _library.Games.Select(game => game.Title).ToArray();
        var batch = await Task.Run(() =>
        {
            var (entries, observed) = BuildRssObservation(source.Id, previous, current, recorded);
            var notices = new List<LauncherNotification>();
            foreach (var (article, key) in entries)
            {
                token.ThrowIfCancellationRequested();
                var detail = RssGameMention(article, gameTitles) ?? feedTitle;
                var target = RssReader.TryWebAddress(article.Link, out var address) ? address.AbsoluteUri : null;
                notices.Add(new(LauncherNotificationKind.Rss, key, article.Title, detail, target));
            }
            return (Notices: notices, Observed: observed);
        }, token);
        token.ThrowIfCancellationRequested();
        if (source.Enabled && RssSubscriptions.Contains(source)) RecordNotifications(batch.Notices, source.Id, batch.Observed);
    }

    private static ((RssArticle Article, string Key)[] NewEntries, string[] Observed) BuildRssObservation(Guid feed,
        RssSnapshot? previous, RssSnapshot current, string[]? recorded)
    {
        var entries = current.Articles.OrderByDescending(article => article.Published)
            .Select(article => (Article: article, Key: RssNotificationKey(feed, article)))
            .DistinctBy(entry => entry.Key, StringComparer.Ordinal).Take(LauncherNotifications.RssFeedKeyLimit).ToArray();
        var observed = entries.Select(entry => entry.Key).ToArray();
        if (recorded == null && previous == null) return ([], observed);

        var known = recorded?.ToHashSet(StringComparer.Ordinal) ?? previous!.Articles
            .Select(article => RssNotificationKey(feed, article)).ToHashSet(StringComparer.Ordinal);
        MigrateRssNotificationKeys(feed, previous, entries, known);
        return (entries.Where(entry => !known.Contains(entry.Key)).ToArray(), observed);
    }

    private static void MigrateRssNotificationKeys(Guid feed, RssSnapshot? previous,
        (RssArticle Article, string Key)[] entries, HashSet<string> known)
    {
        if (!entries.Any(entry => entry.Article.PublisherId != null && !known.Contains(entry.Key))) return;
        var prior = previous?.Articles.Where(article => article.PublisherId == null)
            .Select(article => (Key: LegacyRssNotificationKey(feed, article), Details: Fingerprint(article)))
            .Where(entry => known.Contains(entry.Key)).ToHashSet() ?? [];
        if (prior.Count > 0)
        {
            var uniquePrior = prior.GroupBy(entry => entry.Details).Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single());
            foreach (var sameDetails in entries.GroupBy(entry => Fingerprint(entry.Article)))
            {
                if (sameDetails.Count() != 1 || !uniquePrior.TryGetValue(sameDetails.Key, out var old)) continue;
                var entry = sameDetails.Single();
                if (entry.Article.PublisherId == null && entry.Key != old.Key) continue;
                known.Add(entry.Key);
                prior.Remove(old);
            }
        }

        var groups = entries.Where(entry => entry.Article.PublisherId != null && !known.Contains(entry.Key))
            .GroupBy(entry => LegacyRssNotificationKey(feed, entry.Article))
            .Where(group => known.Contains(group.Key)).ToArray();
        if (groups.Length == 0) return;

        var priorByLink = prior.ToLookup(entry => entry.Key, entry => entry.Details);
        var current = entries.ToDictionary(entry => entry.Key, entry => entry.Article, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            current.TryGetValue(group.Key, out var linkOnlyEntry);
            if (previous == null)
            {
                // With only a legacy cursor, its URL can account for at most one observed entry.
                if (linkOnlyEntry == null) known.Add(group.Last().Key);
                continue;
            }

            var fingerprints = priorByLink[group.Key].ToHashSet();
            if (linkOnlyEntry != null) fingerprints.Remove(Fingerprint(linkOnlyEntry));
            foreach (var sameDetails in group.GroupBy(entry => Fingerprint(entry.Article)))
            {
                if (sameDetails.Count() == 1 && fingerprints.Remove(sameDetails.Key)) known.Add(sameDetails.Single().Key);
            }

            // A stable URL and an unambiguous dated headline can recognize an edited article body.
            var dated = fingerprints.Where(entry => entry.Published.HasValue)
                .GroupBy(entry => (entry.Title, entry.Published)).Where(matches => matches.Count() == 1)
                .Select(matches => matches.Key).ToHashSet();
            foreach (var sameHeadline in group.Where(entry => !known.Contains(entry.Key))
                .GroupBy(entry => (entry.Article.Title, entry.Article.Published)))
            {
                if (sameHeadline.Count() == 1 && dated.Contains(sameHeadline.Key)) known.Add(sameHeadline.Single().Key);
            }
        }

        static (string Title, DateTimeOffset? Published, string Text) Fingerprint(RssArticle article) =>
            (article.Title, article.Published, article.Text);
    }

    private static string RssNotificationKey(Guid feed, RssArticle article) =>
        article.PublisherId is { } id ? LauncherNotifications.Key(LauncherNotificationKind.Rss, feed.ToString("N"), "id", id)
            : LegacyRssNotificationKey(feed, article);

    private static string LegacyRssNotificationKey(Guid feed, RssArticle article) =>
        LauncherNotifications.Key(LauncherNotificationKind.Rss, feed.ToString("N"), article.Link,
            article.Link == null ? article.Title : null, article.Link == null ? article.Published?.ToString("O") : null);

    private ArticleView? FindRssNotificationArticle(LauncherNotification item)
    {
        var articles = RecentRssArticles().ToArray();
        var match = articles.FirstOrDefault(entry => entry.Article.PublisherId != null &&
            RssNotificationKey(entry.FeedId, entry.Article) == item.Key);
        if (match != null) return match;

        var legacy = articles.Where(entry => LegacyRssNotificationKey(entry.FeedId, entry.Article) == item.Key).ToArray();
        if (legacy.Length == 1) return legacy[0];
        var matchingTitles = legacy.Where(entry => entry.Article.Title == item.Title).Take(2).ToArray();
        return matchingTitles.Length == 1 ? matchingTitles[0] : null;
    }

    private Control BuildNotificationHistory()
    {
        var items = _notifications.Items.Where(item => item.IsVisibleTo(SocialNotificationRecipient)).ToArray();
        // Never retain an outgoing notification across account changes.
        var history = new StackPanel { Spacing = 6, Tag = (OpenNotifications, SocialNotificationRecipient) };
        if (items.Length == 0)
        {
            history.Children.Add(Label("No notifications yet.", muted: true));
            return history;
        }
        var markRead = ActionButton("Mark all as read", () => MarkNotificationsRead(), "quiet");
        markRead.HorizontalAlignment = HorizontalAlignment.Left;
        markRead.IsEnabled = items.Any(item => !item.Read);
        AutomationProperties.SetAutomationId(markRead, "MarkNotificationsRead");
        history.Children.Add(markRead);
        foreach (var item in items)
        {
            var row = ActionButton(item.Title, () => OpenNotification(item), "settings-row");
            var title = Label(item.Title);
            title.FontWeight = item.Read ? FontWeight.Normal : FontWeight.SemiBold;
            title.TextWrapping = TextWrapping.Wrap;
            var detail = Label(item.Detail, muted: true);
            detail.TextWrapping = TextWrapping.Wrap;
            row.Content = new StackPanel
            {
                Spacing = 4,
                Children = { title, detail, Label(item.Created.ToLocalTime().ToString("g"), muted: true) }
            };
            AutomationProperties.SetAutomationId(row, $"NotificationHistory.{item.Key}");
            AutomationProperties.SetName(row, $"{item.Title}. {item.Detail}{(item.Read ? "" : ". Unread")}");
            history.Children.Add(row);
        }
        return history;
    }

    private void MarkNotificationsRead(string? key = null)
    {
        try
        {
            _notifications.MarkRead(key, SocialNotificationRecipient);
            RefreshNotifications();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Status("Could not update notification history.");
        }
    }

    private void OpenNotification(LauncherNotification item, bool restore = false)
    {
        if (_closed || !item.IsVisibleTo(SocialNotificationRecipient)) return;
        if (restore) RestoreWindow();
        if (item.Kind == LauncherNotificationKind.FriendPostShared && DialogHost.HasModal)
        {
            _notificationHistoryAfterModal = false;
            _sharedPostAfterModal = item;
            return;
        }
        CloseFooterFlyout();
        MarkNotificationsRead(item.Key);
        switch (item.Kind)
        {
            case LauncherNotificationKind.Transfer:
                Navigate(Page.Web);
                SelectWebView(WebView.Downloads);
                if (item.Target is { } output && (File.Exists(output) || Directory.Exists(output)))
                    ShowWebFiles(output, fromTransfer: true);
                break;
            case LauncherNotificationKind.Discovery:
                Navigate(Page.Discoveries);
                break;
            case LauncherNotificationKind.Update:
                Navigate(Page.About);
                break;
            case LauncherNotificationKind.FriendGameStarted:
            case LauncherNotificationKind.FriendRequestReceived:
            case LauncherNotificationKind.FriendRequestAccepted:
                if (!DialogHost.HasModal) _ = ShowSocialFriends();
                break;
            case LauncherNotificationKind.FriendScreenshotShared:
                if (uint.TryParse(item.Target, out var appId))
                    OpenHub(new CommunityHubLocation(SteamAppId: appId, LocalGame: _library.Games.FirstOrDefault(game => game.SteamId == appId)));
                break;
            case LauncherNotificationKind.FriendPostShared:
                if (item.SharedPost is { } post && post.GameId != Guid.Empty && post.PostId != Guid.Empty)
                    OpenCommunityPost(new CommunityHubLocation(post.GameId, PostId: post.PostId, Review: post.Review));
                break;
            case LauncherNotificationKind.Rss:
                var article = FindRssNotificationArticle(item);
                if (article != null) Navigate(new ViewLocation(Page.RssArticle, Article: article));
                else
                {
                    Navigate(Page.Rss);
                    if (RssReader.TryWebAddress(item.Target, out var address))
                    {
                        if (_library.Preferences.OpenRssLinksInInternalBrowser) OpenRssLinkInWebBrowser(address);
                        else
                        {
                            try { OpenRssWithShell(address.AbsoluteUri); }
                            catch (Win32Exception error) { Status(error.Message); }
                        }
                    }
                }
                break;
        }
    }
}
