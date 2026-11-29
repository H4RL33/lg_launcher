using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private readonly LauncherNotifications _notifications;
    private WindowsNotifications? _windowsNotifications;

    private void InitializeNotifications()
    {
        var bell = Symbol("LG.Icon.Info", 17);
        bell.Data = LucideIconCatalog.Find("bell")?.Geometry ?? bell.Data;
        NotificationIcon.Content = bell;
        Click(OpenNotifications, () => Navigate(Page.Notifications));
        RefreshNotificationCount();

        if (OperatingSystem.IsWindows() && !_verification)
            _windowsNotifications = new WindowsNotifications(this);
    }

    private void RefreshNotificationCount()
    {
        var unread = _notifications.Items.Count(item => !item.Read);
        NotificationCount.Text = unread == 0 ? "" : unread.ToString();
        NotificationCount.IsVisible = unread > 0;
        var name = unread == 0 ? "Notifications" : $"Notifications, {unread} unread";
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
            RefreshNotificationCount();
            if (_page == Page.Notifications) Render();
            if (_windowsNotifications is not { } windows) return true;
            if (added.Count == 1)
            {
                var item = added[0];
                windows.Notify(item.Title, item.Detail, () => OpenNotification(item, restore: true));
            }
            else
            {
                windows.Notify("New launcher notifications", $"You have {added.Count} new notifications.", () =>
                {
                    if (_closed) return;
                    RestoreWindow();
                    Navigate(Page.Notifications);
                });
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
        var feedTitle = RssName(source);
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
        var groups = entries.Where(entry => entry.Article.PublisherId != null && !known.Contains(entry.Key))
            .GroupBy(entry => LegacyRssNotificationKey(feed, entry.Article))
            .Where(group => known.Contains(group.Key)).ToArray();
        if (groups.Length == 0) return;

        var prior = previous?.Articles.Where(article => article.PublisherId == null)
            .ToLookup(article => LegacyRssNotificationKey(feed, article));
        var current = entries.ToDictionary(entry => entry.Key, entry => entry.Article, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var fingerprints = prior?[group.Key].Select(Fingerprint).ToHashSet() ?? [];
            var previousCount = fingerprints.Count;
            var hasLinkOnlyEntry = current.TryGetValue(group.Key, out var linkOnlyEntry);
            var consumedLinkOnlyEntry = linkOnlyEntry != null && fingerprints.Remove(Fingerprint(linkOnlyEntry));
            foreach (var entry in group)
            {
                if (fingerprints.Remove(Fingerprint(entry.Article))) known.Add(entry.Key);
            }

            // Each legacy entry can account for one ID. Older entries are the fallback when the feed edited old text.
            var unmatched = fingerprints.Count - (hasLinkOnlyEntry && !consumedLinkOnlyEntry ? 1 : 0);
            if (previousCount == 0 && !hasLinkOnlyEntry) unmatched = 1;
            known.UnionWith(group.Reverse().Where(entry => !known.Contains(entry.Key)).Take(unmatched).Select(entry => entry.Key));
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

    private void RenderNotifications()
    {
        PageTitle.Text = "Notifications";
        if (_notifications.Items.Count == 0)
        {
            PageBody.Children.Add(Label("No notifications yet.", muted: true));
            return;
        }

        var markRead = ActionButton("Mark all as read", () => MarkNotificationsRead(), "quiet");
        markRead.HorizontalAlignment = HorizontalAlignment.Left;
        markRead.IsEnabled = _notifications.Items.Any(item => !item.Read);
        PageBody.Children.Add(markRead);
        foreach (var item in _notifications.Items)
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
            AutomationProperties.SetName(row, $"{item.Title}. {item.Detail}{(item.Read ? "" : ". Unread")}");
            PageBody.Children.Add(row);
        }
    }

    private void MarkNotificationsRead(string? key = null)
    {
        try
        {
            _notifications.MarkRead(key);
            RefreshNotificationCount();
            if (_page == Page.Notifications) Render();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Status("Could not update notification history.");
        }
    }

    private void OpenNotification(LauncherNotification item, bool restore = false)
    {
        if (_closed) return;
        if (restore) RestoreWindow();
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
