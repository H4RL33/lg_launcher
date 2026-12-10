using System.Net;
using Avalonia.Controls;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private Button CommunityShareButton(SocialAccountsClient client, SocialSession session, Guid postId, bool review,
        CancellationToken pageToken) =>
        ActionButton("Share", () => _ = ShowCommunityShare(client, session, postId, review, pageToken), "quiet");

    private async Task ShowCommunityShare(SocialAccountsClient client, SocialSession session, Guid postId, bool review,
        CancellationToken pageToken)
    {
        if (DialogHost.HasModal || pageToken.IsCancellationRequested || !ReferenceEquals(session, _socialSession))
            return;

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(pageToken);
        var token = lifetime.Token;
        var dialog = new ModalDialog(review ? "Share review" : "Share post", 460);
        var status = CommunityStatus("Loading friends…");
        var recipient = Guid.Empty;
        Button? picker = null;
        var send = DialogActions(dialog, "Send", null, defaultAction: false);
        send.IsEnabled = false;
        Click(send, () => _ = Send());
        dialog.Body.Children.Add(status);
        dialog.Closed += (_, _) => lifetime.Cancel();
        using var closeOnLeave = pageToken.Register(() => Dispatcher.UIThread.Post(() => dialog.Close()));
        var shown = ShowModal(dialog);

        try
        {
            if (_socialFriends == null)
                await RefreshSocialFriends(token);
            if (IsCurrent() && _socialFriends?.Friends is { Length: > 0 } friends)
            {
                var roster = friends.OrderBy(friend => friend.Username, StringComparer.CurrentCultureIgnoreCase)
                    .ToDictionary(friend => friend.Id);
                var nameCounts = friends.GroupBy(friend => friend.Username, StringComparer.CurrentCultureIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.CurrentCultureIgnoreCase);
                picker = BuildChoicePicker("Friend", roster.Keys, Guid.Empty, FormatFriend, selected =>
                {
                    recipient = selected;
                    status.IsVisible = false;
                    send.IsEnabled = true;
                    return true;
                }, textSearch: true);
                Field(dialog.Body, "Friend", picker);
                status.IsVisible = false;

                string FormatFriend(Guid id)
                {
                    if (!roster.TryGetValue(id, out var friend))
                        return "Choose a friend";
                    return nameCounts[friend.Username] > 1 ? $"{friend.Username} · {friend.FriendCode}" : friend.Username;
                }
            }
            else if (IsCurrent())
            {
                status.Text = "Add a friend before sharing a post.";
            }
        }
        catch (Exception error) when (IsCommunityError(error))
        {
            if (IsCurrent())
                status.Text = CommunityPageError(error, "Could not load your friends.");
        }
        await shown;

        bool IsCurrent() => !token.IsCancellationRequested && ReferenceEquals(session, _socialSession);

        async Task Send()
        {
            if (!IsCurrent() || !send.IsEnabled || picker == null || recipient == Guid.Empty)
                return;

            send.IsEnabled = false;
            picker.IsEnabled = false;
            try
            {
                await client.ShareCommunityPost(session, recipient, postId, review, token);
                if (IsCurrent())
                {
                    dialog.Close(true);
                    Status(review ? "Review shared." : "Post shared.");
                }
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (IsCurrent())
                {
                    status.IsVisible = true;
                    status.Text = error is SocialAccountException { Status: HttpStatusCode.NotFound, IsUnknownRoute: false }
                        ? "This post is unavailable to that friend."
                        : CommunityPageError(error, "Could not share this post.");
                }
            }
            finally
            {
                if (IsCurrent())
                {
                    picker.IsEnabled = true;
                    send.IsEnabled = true;
                }
            }
        }
    }

    private async Task ReadCommunityShareNotices(SocialAccountsClient client, SocialSession session, CancellationToken token)
    {
        try
        {
            var notices = await client.GetCommunityShareNotices(session, token);
            if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession) ||
                SocialNotificationRecipient is not { } recipient)
                return;

            const LauncherNotificationKind kind = LauncherNotificationKind.FriendPostShared;
            RecordNotifications(notices.Select(notice =>
            {
                var review = notice.Kind == "review";
                var username = string.IsNullOrWhiteSpace(notice.Username) ? "A friend" : notice.Username;
                return new LauncherNotification(kind, LauncherNotifications.Key(kind, recipient, notice.Id.ToString("N")),
                    $"{username} shared a {(review ? "review" : "post")}", "Community",
                    SocialRecipient: recipient, SharedPost: new(notice.GameId, notice.PostId, review));
            }));
        }
        catch (Exception error) when (IsCommunityError(error))
        {
            // Share polling is independent of presence and also runs against older services.
        }
    }
}
