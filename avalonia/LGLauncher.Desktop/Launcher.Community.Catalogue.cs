using System.Globalization;
using Avalonia.Controls;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private Control BuildCommunityCatalogueMatch(CommunityHubLocation location, Game localGame, SocialAccountsClient client,
        SocialSession session, CancellationToken token)
    {
        var query = CommunityTextField(localGame.Title, "Search game catalogue", 160);
        var status = CommunityStatus("");
        var results = new StackPanel { Spacing = 8 };
        var search = ActionButton("Search catalogue", null, "primary");
        var request = ActionButton("Request a game", null, "quiet");
        var requestForm = new StackPanel { Spacing = 8, IsVisible = false };
        var title = CommunityTextField(localGame.Title, "Title", 160);
        var platform = CommunityTextField(null, "Platform", 80);
        var release = CommunityTextField(null, "Release year", 4);
        var notes = CommunityTextField(null, "Notes", 500, multiline: true);
        var reference = CommunityTextField(null, "Submission reference", 36);
        var submit = ActionButton("Submit for approval", null, "primary");
        var check = ActionButton("Check status", null, "quiet");
        var panel = new StackPanel { Name = "CommunityCatalogueMatch", Spacing = 12 };
        panel.Children.Add(Heading("Find this game"));
        Field(panel, "Game title or alias", query);
        panel.Children.Add(Actions(search, request));
        panel.Children.Add(status);
        panel.Children.Add(results);
        panel.Children.Add(requestForm);
        Field(requestForm, "Title", title);
        Field(requestForm, "Platform (optional)", platform);
        Field(requestForm, "Release year (optional)", release);
        Field(requestForm, "Notes (optional)", notes);
        requestForm.Children.Add(submit);
        var checkForm = new StackPanel { Spacing = 8, IsVisible = false };
        Field(checkForm, "Submission reference", reference);
        checkForm.Children.Add(check);
        panel.Children.Add(checkForm);
        Click(search, () => _ = Search());
        Click(request, () => requestForm.IsVisible = checkForm.IsVisible = !requestForm.IsVisible);
        Click(submit, () => _ = Submit());
        Click(check, () => _ = ReadStatus());
        _ = Search();
        return CommunitySurface(panel);

        async Task Search()
        {
            if (!search.IsEnabled || token.IsCancellationRequested) return;
            if (OptionalText(query) is not { } terms)
            {
                status.Text = "Enter a game title or alias.";
                return;
            }
            search.IsEnabled = false;
            status.Text = "Searching the catalogue…";
            try
            {
                var matches = await client.CommunityCommand<CommunityGameList>(session, "catalogue", new { action = "search", query = terms }, token);
                token.ThrowIfCancellationRequested();
                results.Children.Clear();
                foreach (var game in matches.Games)
                {
                    var match = new StackPanel { Spacing = 5 };
                    match.Children.Add(Heading(game.Title));
                    var releaseYear = game.ReleaseYear ?? game.ReleaseDate?.Year;
                    var caption = string.Join(" · ", new[] { game.Platform, releaseYear?.ToString(CultureInfo.CurrentCulture) }
                        .Where(value => !string.IsNullOrWhiteSpace(value)));
                    if (caption.Length > 0) match.Children.Add(Label(caption, muted: true));
                    if (game.Aliases is { Length: > 0 } aliases) match.Children.Add(Label(string.Join(", ", aliases), muted: true));
                    match.Children.Add(ActionButton("Link this game", () => _ = Match(game.Id, game.Title), "quiet"));
                    results.Children.Add(match);
                }
                status.Text = matches.Games.Length == 0 ? "No matches. Try another title or request the game." : "";
            }
            catch (Exception error) when (IsCommunityError(error)) { Report(error, "Could not search the catalogue."); }
            finally { search.IsEnabled = true; }
        }

        async Task Submit()
        {
            if (!submit.IsEnabled || token.IsCancellationRequested) return;
            if (OptionalText(title) is not { } titleText)
            {
                status.Text = "Enter the game title.";
                return;
            }
            int? releaseYear = null;
            if (OptionalText(release) is { } year)
            {
                if (!int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed is < 1900 or > 2200)
                {
                    status.Text = "Enter a four-digit release year.";
                    return;
                }
                releaseYear = parsed;
            }
            submit.IsEnabled = false;
            try
            {
                var submitted = await client.CommunityCommand<CommunitySubmission>(session, "catalogue", new
                {
                    action = "submit", title = titleText, platform = OptionalText(platform), releaseYear, notes = OptionalText(notes)
                }, token);
                token.ThrowIfCancellationRequested();
                reference.Text = submitted.SubmissionId.ToString();
                requestForm.IsVisible = false;
                status.Text = "Request submitted for approval. Keep the submission reference to check its status.";
            }
            catch (Exception error) when (IsCommunityError(error)) { Report(error, "Could not submit the game request."); }
            finally { submit.IsEnabled = true; }
        }

        async Task ReadStatus()
        {
            if (!check.IsEnabled || token.IsCancellationRequested) return;
            if (!Guid.TryParse(reference.Text, out var submissionId))
            {
                status.Text = "Enter your submission reference.";
                return;
            }
            check.IsEnabled = false;
            try
            {
                var result = await client.CommunityCommand<CommunityCatalogueStatus>(session, "catalogue",
                    new { action = "status", submissionId }, token);
                token.ThrowIfCancellationRequested();
                if (result.GameId is { } gameId)
                {
                    var approved = await ResolveCommunityGame(client, session, location with { GameId = gameId }, token);
                    token.ThrowIfCancellationRequested();
                    if (approved != null)
                    {
                        status.Text = "Request approved.";
                        await Match(gameId, approved.Title);
                    }
                }
                else status.Text = result.SubmissionStatus == "rejected" ? "Request declined." : "Request pending approval.";
            }
            catch (Exception error) when (IsCommunityError(error)) { Report(error, "Could not check the game request."); }
            finally { check.IsEnabled = true; }
        }

        async Task Match(Guid gameId, string gameTitle)
        {
            if (token.IsCancellationRequested || !await Confirm("Link to catalogue game",
                $"Link {localGame.Title} in your library to {gameTitle} in the Community catalogue?", "Link game")) return;
            if (!token.IsCancellationRequested && SaveCommunityMatch(localGame, gameId)) OpenHub(location with { GameId = gameId });
        }

        void Report(Exception error, string fallback)
        {
            if (!token.IsCancellationRequested) status.Text = CommunityPageError(error, fallback);
        }
    }

    private sealed record CommunityCatalogueStatus(string SubmissionStatus, Guid? GameId);
}
