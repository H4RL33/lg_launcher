using System.Net;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private async Task ShowSocialFriends()
    {
        if (_socialSession is not { } session || _socialAccounts is not { } client) return;
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var dialog = new ModalDialog("Friends", 560);
        var close = ActionButton("Close", () => dialog.Close(), "quiet");
        dialog.Footer.Children.Add(close);
        dialog.InitialFocus = close;

        var status = Label("Loading friends…", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var controls = new StackPanel { Spacing = 10 };
        var incoming = new StackPanel { Spacing = 5 };
        var outgoing = new StackPanel { Spacing = 5 };
        var friends = new StackPanel { Spacing = 5 };
        var avatars = new Dictionary<Guid, (Guid Revision, WriteableBitmap Image)>();
        var pictureTargets = new Dictionary<Guid, (Guid Revision, SocialAvatarView View)>();
        var load = Task.CompletedTask;
        SocialFriendsSnapshot? displayed = null;
        dialog.Body.Children.Add(controls);
        dialog.Body.Children.Add(status);
        var requestsIn = Section("Incoming requests", incoming);
        var requestsOut = Section("Sent requests", outgoing);
        var roster = Section("Your friends", friends);
        dialog.Body.Children.Add(requestsIn);
        dialog.Body.Children.Add(requestsOut);
        dialog.Body.Children.Add(roster);
        requestsIn.IsVisible = requestsOut.IsVisible = roster.IsVisible = false;
        var field = ModalTextField(null, "Friend code to add");
        field.MaxLength = 40;
        field.PlaceholderText = "Friend code";
        var busy = false;
        dialog.Closed += (_, _) =>
        {
            lifetime.Cancel();
            SocialFriendsChanged -= RenderFriends;
            ReleaseAvatars();
        };
        SocialFriendsChanged += RenderFriends;
        var shown = ShowModal(dialog);
        await Initialize();
        await shown;

        bool IsCurrent() => !token.IsCancellationRequested && ReferenceEquals(session, _socialSession);

        async Task Initialize()
        {
            try
            {
                var profile = _socialProfile ?? await client.GetProfile(session, token);
                if (!IsCurrent()) return;
                var code = ModalTextField(profile.FriendCode, "Friend code");
                code.IsReadOnly = true;
                var copy = ActionButton("Copy", () => _ = CopyCode(profile.FriendCode), "quiet");
                AutomationProperties.SetName(copy, "Copy friend code");
                Field(controls, "Your friend code", FriendField(code, copy));
                var send = ActionButton("Send request", () => _ = SendRequest(), "primary");
                Field(controls, "Add a friend", FriendField(field, send));
                var share = CompactToggle(ShareSocialActivity);
                AutomationProperties.SetName(share, "Share activity with friends");
                controls.Children.Add(PreferenceRow("Share activity with friends", share,
                    "Share this launcher’s status and games with accepted friends."));
                share.IsCheckedChanged += (_, _) =>
                {
                    var requested = share.IsChecked == true;
                    if (!IsCurrent() || requested == ShareSocialActivity) return;
                    if (!SetShareSocialActivity(requested)) share.IsChecked = ShareSocialActivity;
                };
                RenderFriends();
                await RefreshSocialFriends(token);
                if (IsCurrent()) status.IsVisible = false;
            }
            catch (Exception error) when (IsFriendsError(error))
            {
                ReportError(error);
            }
        }

        Task SendRequest()
        {
            var code = SocialAccountsClient.NormalizeFriendCode(field.Text);
            if (code == null)
            {
                ShowMessage("Enter a valid friend code.");
                return Task.CompletedTask;
            }
            return Update(() => client.SendFriendRequest(session, code, token), "Friend request sent.",
                "That friend code is unavailable.", () => field.Clear());
        }

        async Task Remove(SocialFriend friend)
        {
            var name = FriendName(friend.Username, friend.FriendCode);
            if (!IsCurrent() || !await Confirm("Remove friend", $"Remove {name} from your friends?", "Remove", destructive: true))
                return;
            await Update(() => client.RemoveFriend(session, friend.Id, token), "Friend removed.");
        }

        async Task Update(Func<Task> change, string message, string? missing = null, Action? saved = null)
        {
            if (busy || !IsCurrent()) return;
            busy = true;
            controls.IsEnabled = requestsIn.IsEnabled = requestsOut.IsEnabled = roster.IsEnabled = false;
            try
            {
                await change();
                if (!IsCurrent()) return;
                saved?.Invoke();
                ShowMessage(message);
                await RefreshSocialFriends(token);
            }
            catch (Exception error) when (IsFriendsError(error))
            {
                ReportError(error, missing);
            }
            finally
            {
                busy = false;
                if (IsCurrent()) controls.IsEnabled = requestsIn.IsEnabled = requestsOut.IsEnabled = roster.IsEnabled = true;
            }
        }

        void RenderFriends()
        {
            if (!IsCurrent())
            {
                if (token.IsCancellationRequested) return;
                controls.Children.Clear();
                incoming.Children.Clear();
                outgoing.Children.Clear();
                friends.Children.Clear();
                requestsIn.IsVisible = requestsOut.IsVisible = roster.IsVisible = false;
                ReleaseAvatars();
                ShowMessage("Your session has ended. Sign in again from Settings.");
                return;
            }
            if (_socialFriends is not { } snapshot) return;
            if (displayed?.Friends.SequenceEqual(snapshot.Friends) != true)
            {
                friends.Children.Clear();
                pictureTargets.Clear();
                foreach (var friend in snapshot.Friends)
                {
                    var avatar = new SocialAvatarView(34);
                    if (friend.HasAvatar && friend.AvatarRevision is { } revision)
                    {
                        pictureTargets[friend.Id] = (revision, avatar);
                        if (avatars.TryGetValue(friend.Id, out var cached) && cached.Revision == revision) avatar.Show(cached.Image);
                    }
                    var remove = ActionButton("Remove", () => _ = Remove(friend), "quiet");
                    AutomationProperties.SetName(remove, "Remove " + FriendName(friend.Username, friend.FriendCode));
                    friends.Children.Add(FriendRow(friend.Username, friend.FriendCode, FriendStatus(friend), avatar, remove));
                }
                foreach (var id in avatars.Keys.ToArray())
                {
                    if (pictureTargets.TryGetValue(id, out var target) && target.Revision == avatars[id].Revision) continue;
                    avatars.Remove(id, out var dropped);
                    dropped.Image.Dispose();
                }
                if (snapshot.Friends.Length == 0) friends.Children.Add(Label("No friends yet.", muted: true));
                roster.IsVisible = true;
            }
            if (displayed?.Incoming.SequenceEqual(snapshot.Incoming) != true)
            {
                incoming.Children.Clear();
                foreach (var request in snapshot.Incoming)
                {
                    var accept = ActionButton("Accept", () => _ = Update(
                        () => client.AcceptFriendRequest(session, request.Id, token), "Friend added.", "That request is no longer available."), "primary");
                    var decline = ActionButton("Decline", () => _ = Update(
                        () => client.RemoveFriend(session, request.Id, token), "Request declined."), "quiet");
                    incoming.Children.Add(FriendRow(request.Username, request.FriendCode, request.FriendCode,
                        new SocialAvatarView(34), Actions(accept, decline)));
                }
            }
            if (displayed?.Outgoing.SequenceEqual(snapshot.Outgoing) != true)
            {
                outgoing.Children.Clear();
                foreach (var request in snapshot.Outgoing)
                {
                    var cancel = ActionButton("Cancel request", () => _ = Update(
                        () => client.RemoveFriend(session, request.Id, token), "Request cancelled."), "quiet");
                    outgoing.Children.Add(FriendRow(request.Username, request.FriendCode, request.FriendCode,
                        new SocialAvatarView(34), cancel));
                }
            }
            requestsIn.IsVisible = snapshot.Incoming.Length != 0;
            requestsOut.IsVisible = snapshot.Outgoing.Length != 0;
            displayed = snapshot;
            if (load.IsCompleted) load = LoadAvatars();
        }

        void ReleaseAvatars()
        {
            foreach (var avatar in avatars.Values) avatar.Image.Dispose();
            avatars.Clear();
            pictureTargets.Clear();
        }

        async Task LoadAvatars()
        {
            foreach (var (id, target) in pictureTargets.ToArray())
            {
                if (!IsCurrent()) return;
                if (avatars.TryGetValue(id, out var cached) && cached.Revision == target.Revision) continue;
                try
                {
                    var pixels = await client.GetFriendAvatar(session, id, token);
                    if (!IsCurrent()) return;
                    if (pixels == null || !pictureTargets.TryGetValue(id, out var current) || current.Revision != target.Revision) continue;
                    var image = SocialAvatarImage.Render(pixels);
                    if (avatars.Remove(id, out var old)) old.Image.Dispose();
                    avatars.Add(id, (target.Revision, image));
                    current.View.Show(image);
                }
                catch (Exception error) when (IsFriendsError(error))
                {
                    return;
                }
            }
        }

        async Task CopyCode(string code)
        {
            try
            {
                if (Clipboard is not { } clipboard) throw new InvalidOperationException("The clipboard is unavailable.");
                await clipboard.SetTextAsync(code);
                if (IsCurrent()) ShowMessage("Friend code copied.");
            }
            catch (Exception error) when (error is ExternalException or InvalidOperationException or IOException)
            {
                if (IsCurrent()) ShowMessage("Could not copy the friend code.");
            }
        }

        void ReportError(Exception error, string? missing = null)
        {
            if (token.IsCancellationRequested) return;
            if (error is SocialAccountException { Status: HttpStatusCode.Unauthorized })
            {
                if (ReferenceEquals(_socialSession, session)) SetSocialSession(null);
                controls.IsEnabled = requestsIn.IsEnabled = requestsOut.IsEnabled = roster.IsEnabled = false;
                ShowMessage("Your session has ended. Sign in again from Settings.");
                return;
            }
            if (!IsCurrent()) return;
            ShowMessage(error switch
            {
                SocialAccountException { Status: HttpStatusCode.NotFound } when missing != null => missing,
                SocialAccountException { Status: HttpStatusCode.Conflict } => "The friends or requests limit has been reached.",
                SocialAccountException { Status: HttpStatusCode.TooManyRequests } => "Too many requests. Try again shortly.",
                SocialAccountException { Status: HttpStatusCode.UnprocessableEntity } => "That request could not be sent. Check the friend code.",
                _ => "Could not reach Friends. Try again shortly."
            });
        }

        void ShowMessage(string message)
        {
            status.Text = message;
            status.IsVisible = true;
        }
    }

    private static Grid FriendField(TextBox input, Button action)
    {
        var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 6, Children = { input, action } };
        Grid.SetColumn(action, 1);
        return row;
    }

    private static Grid FriendRow(string username, string code, string detail, SocialAvatarView avatar, Control action)
    {
        var description = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Label(FriendName(username, code)) }
        };
        if (detail != code || !string.IsNullOrEmpty(username)) description.Children.Add(Label(detail, muted: true));
        action.VerticalAlignment = VerticalAlignment.Center;
        avatar.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto"),
            ColumnSpacing = 9,
            Children = { avatar, description, action }
        };
        Grid.SetColumn(description, 1);
        Grid.SetColumn(action, 2);
        return row;
    }

    private static string FriendName(string username, string code) => string.IsNullOrEmpty(username) ? code : username;

    private static string FriendStatus(SocialFriend friend) => friend.Status switch
    {
        "playing" when !string.IsNullOrEmpty(friend.Game) => "Playing: " + friend.Game,
        "online" => "Online",
        "away" => "Away (Inactive)",
        _ => "Offline"
    };

    private static bool IsFriendsError(Exception error) =>
        error is SocialAccountException or HttpRequestException or InvalidDataException or IOException or OperationCanceledException;
}
