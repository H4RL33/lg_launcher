using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly FilePickerFileType AudioFiles = new("Theme music (MP3, OGG, Opus, WAV)") { Patterns = ["*.mp3", "*.ogg", "*.opus", "*.wav"] };
    private static readonly FilePickerFileType IconFiles = new("Icon images") { Patterns = ["*.ico", "*.png", "*.jpg", "*.jpeg", "*.bmp"] };

    private async Task ShowGameMetadata(Game game)
    {
        if (!_library.Games.Contains(game)) return;
        var gameTitle = Label(game.Title, muted: true);
        gameTitle.TextWrapping = TextWrapping.NoWrap;
        gameTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(gameTitle, game.Title);
        var dialog = new ModalDialog("Manage metadata", 540, headingTrailing: gameTitle)
        {
            MaxWidth = 540,
            Width = double.NaN,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
        var token = lifetime.Token;
        dialog.Closed += (_, _) => lifetime.Cancel();
        var initial = GameMedia.From(game);
        var imagesDefault = game.SteamId > 0 ? "Automatic Steam artwork" : "No custom artwork";
        var onlineChoices = new Dictionary<MediaFileField, SteamGridDbArtwork>();
        var backdrop = FieldFor("Backdrop artwork", imagesDefault, initial.Backdrop, Images, "1920 × 1080 px recommended (16:9)", SteamGridDbKind.Backdrop);
        var portrait = FieldFor("Portrait artwork", imagesDefault, initial.Portrait, Images, "600 × 900 px recommended (2:3)", SteamGridDbKind.Portrait);
        var logo = FieldFor("Game logo", game.SteamId > 0 ? "Automatic Steam logo" : "Use the game title", initial.Logo, Images,
            "Wide transparent PNG recommended (e.g. 720 × 192 px)", SteamGridDbKind.Logo);
        var icon = FieldFor("Game icon", "Automatic game icon", initial.Icon, IconFiles,
            "256 × 256 px transparent PNG recommended", SteamGridDbKind.Icon);
        const string positionLabel = "Recently played logo position";
        var logoPosition = new NumericUpDown
        {
            Value = game.EffectiveRecentLogoPosition, Minimum = 0, Maximum = 100, Increment = 1, FormatString = "0",
            Width = 118, HorizontalAlignment = HorizontalAlignment.Right, Classes = { "lg-number" }
        };
        AutomationProperties.SetName(logoPosition, positionLabel);
        var alignment = PreferenceRow(positionLabel, logoPosition, "0 at the top, 50 in the centre, 100 at the bottom.");
        var music = FieldFor("Theme music", game.SteamId > 0 ? "Use an installed Steam soundtrack when matched" : "No theme music",
            initial.Music, AudioFiles, allowAudioUrl: OperatingSystem.IsWindows());
        var fields = new StackPanel { Spacing = 13, Children = { backdrop, portrait, logo, icon, alignment, music } };
        RawgMetadata? selectedRawg = null;
        if (game.WantsRawg)
        {
            var current = Label(game.UsesRawg ? game.Rawg.Name : "No match selected", muted: true);
            var credit = RawgLink();
            credit.IsVisible = game.UsesRawg;
            var find = ActionButton("Find on RAWG", async () =>
            {
                if (await FindRawgGame(game, token) is not { } match || token.IsCancellationRequested) return;
                selectedRawg = match;
                current.Text = match.Name;
                credit.IsVisible = true;
            });
            fields.Children.Add(SettingsActionRow(new StackPanel
            {
                Spacing = 3, Children = { Label("RAWG genres and tags"), current, credit }
            }, find));
        }
        dialog.Body.Children.Add(fields);
        var message = Label("", muted: true);
        message.IsVisible = false;
        dialog.Body.Children.Add(message);

        Button? submit = null;
        submit = DialogActions(dialog, "Save changes", async () =>
        {
            if (submit == null || !submit.IsEnabled) return;
            if (logoPosition.Value is not { } position || position is < 0 or > 100 || Decimal.Truncate(position) != position)
            {
                message.IsVisible = true;
                message.Text = "Enter a whole logo position from 0 to 100.";
                return;
            }
            int? savedPosition = position == Game.CenteredLogoPosition ? null : (int)position;
            var choices = new MediaChoices(Choice(backdrop), Choice(portrait), Choice(logo), Choice(icon), Choice(music, allowAudioUrl: true));
            if (!choices.HasChanges && savedPosition == game.RecentLogoPosition && selectedRawg == null)
            {
                dialog.Close(true);
                return;
            }

            submit.IsEnabled = fields.IsEnabled = false;
            message.IsVisible = true;
            message.Text = choices.Music.AudioAddress != null ? "Downloading and encoding audio…"
                : choices.HasChanges ? "Importing files…" : "Saving metadata…";
            try
            {
                if (await SaveGameMedia(game, choices, savedPosition, token, selectedRawg))
                {
                    dialog.Close(true);
                    Render();
                    Status("Game metadata updated.");
                }
                else if (!token.IsCancellationRequested)
                    message.Text = "The metadata could not be saved. Check that your profile is writable and try again.";
            }
            catch (Exception error) when (IsArtworkError(error))
            {
                if (!token.IsCancellationRequested) message.Text = error.Message;
            }
            finally
            {
                if (!token.IsCancellationRequested) submit.IsEnabled = fields.IsEnabled = true;
            }
        });
        await ShowModal(dialog);

        MediaFileField FieldFor(string label, string defaultLabel, MediaAsset existing, FilePickerFileType format,
            string? advice = null, SteamGridDbKind? kind = null, bool allowAudioUrl = false)
        {
            if (allowAudioUrl)
                return new(label, defaultLabel, existing.Id != null, existing.FileName, advice, BrowseLocal, BrowseAudioUrl, "Use audio URL");
            return new(label, defaultLabel, existing.Id != null, existing.FileName, advice, BrowseLocal,
                kind.HasValue ? BrowseOnline : null);

            async Task<string?> BrowseLocal()
            {
                try
                {
                    var path = await PickLocalPath("Choose " + label.ToLowerInvariant(), null, format);
                    return token.IsCancellationRequested ? null : path;
                }
                catch (Exception error) when (IsArtworkError(error))
                {
                    if (!token.IsCancellationRequested) await Notice("Could not open file picker", error.Message);
                    return null;
                }
            }

            async Task BrowseOnline(MediaFileField field)
            {
                if (kind is not { } artworkKind) return;
                if (await BrowseSteamGridDb(game, artworkKind, token) is not { } artwork || token.IsCancellationRequested) return;
                onlineChoices[field] = artwork;
                field.SelectFile(artwork.Image.AbsoluteUri, SteamGridDbFileName(artwork));
            }

            async Task BrowseAudioUrl(MediaFileField field)
            {
                if (await PickThemeAudioUrl() is { } address && !token.IsCancellationRequested)
                    field.SelectFile(address.AbsoluteUri, address.IdnHost + " audio");
            }
        }

        MediaChoice Choice(MediaFileField field, bool allowAudioUrl = false)
        {
            if (allowAudioUrl && ThemeAudioUrlImport.TryParseAddress(field.SelectedPath, out var address))
                return new(null, false, AudioAddress: address);
            var online = onlineChoices.GetValueOrDefault(field);
            return new(field.SelectedPath, field.ResetRequested, online?.Image.AbsoluteUri == field.SelectedPath ? online : null);
        }
    }

    private async Task<Uri?> PickThemeAudioUrl()
    {
        var dialog = new ModalDialog("Use audio URL", 460);
        var address = new TextBox { Classes = { "lg" }, PlaceholderText = "https://", MaxLength = 4096 };
        AutomationProperties.SetName(address, "Audio URL");
        var error = Label("", muted: true);
        error.IsVisible = false;
        dialog.Body.Children.Add(Label("Enter the URL of a single video or audio track. This requires yt-dlp and FFmpeg.", muted: true));
        dialog.Body.Children.Add(address);
        dialog.Body.Children.Add(error);
        Uri? selected = null;
        DialogActions(dialog, "Use URL", () =>
        {
            if (ThemeAudioUrlImport.TryParseAddress(address.Text, out selected)) dialog.Close(true);
            else
            {
                error.Text = "Enter a valid HTTP or HTTPS audio URL.";
                error.IsVisible = true;
                address.Focus();
            }
        });
        dialog.InitialFocus = address;
        return await ShowModal(dialog) ? selected : null;
    }

    private async Task<bool> SaveGameMedia(Game game, MediaChoices choices, int? logoPosition, CancellationToken token,
        RawgMetadata? selectedRawg = null)
    {
        if (_replacingArtwork) return false;
        _replacingArtwork = true;
        var original = GameMedia.From(game);
        var originalPosition = game.ArtworkPosition;
        var originalLogoPosition = game.RecentLogoPosition;
        var stagedFiles = new List<string>();
        var committed = false;
        try
        {
            var updated = await Task.Run(async () => new GameMedia(
                await Import(choices.Backdrop, original.Backdrop, "Backdrop artwork", 2560),
                await Import(choices.Portrait, original.Portrait, "Portrait artwork", PortraitBitmapWidth, PortraitBitmapHeight),
                await Import(choices.Logo, original.Logo, "Game logo", 800),
                await Import(choices.Icon, original.Icon, "Game icon", 256, 256),
                await Import(choices.Music, original.Music, "Theme music", null)), token);
            if (token.IsCancellationRequested || _closed || !_library.Games.Contains(game)) return false;
            var originalRawg = game.Rawg;
            if (selectedRawg != null) game.Rawg = selectedRawg;
            updated.Apply(game);
            game.RecentLogoPosition = logoPosition;
            if (updated.Backdrop.Id != original.Backdrop.Id) game.ArtworkPosition = null;
            var previouslyUnsaved = _saveFailed;
            committed = Save();
            if (!committed)
            {
                original.Apply(game);
                game.Rawg = originalRawg;
                game.ArtworkPosition = originalPosition;
                game.RecentLogoPosition = originalLogoPosition;
                _saveFailed = previouslyUnsaved;
            }
            else if (updated.Icon.Id != original.Icon.Id && _entries.TryGetValue(game, out var entry) && entry.Requested)
            {
                entry.SetIcon(null, null);
                LoadIcon(entry);
            }
            return committed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        finally
        {
            _replacingArtwork = false;
            if (!committed)
            {
                foreach (var destination in stagedFiles)
                {
                    try { File.Delete(destination); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }

        async Task<MediaAsset> Import(MediaChoice choice, MediaAsset current, string label, int? maximumWidth, int? maximumHeight = null)
        {
            token.ThrowIfCancellationRequested();
            if (choice.Reset) return default;
            if (choice.Source == null && choice.AudioAddress == null) return current;
            var id = Guid.NewGuid().ToString("N");
            var audio = !maximumWidth.HasValue;
            if (audio) id += choice.AudioAddress != null ? ".opus" : ThemeAudioImport.StorageExtension(choice.Source!);
            var destination = audio ? _store.ThemeMusicPath(id) : _store.CustomArtworkPath(id);
            if (destination == null) throw new InvalidDataException("Could not prepare profile storage for " + label.ToLowerInvariant() + ".");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                stagedFiles.Add(destination);
                if (choice.AudioAddress is { } address)
                {
                    await ThemeAudioUrlImport.ImportAsync(address, destination, token);
                    return new MediaAsset(id, address.IdnHost + ".opus");
                }
                if (choice.Online is { } artwork && maximumWidth is { } width)
                {
                    await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                        await _steamGridDb.CopyImageAsync(artwork.Image, output, 32 * 1024 * 1024, token);
                    using var picture = ReadBitmap(destination, width, maximumHeight);
                    return new MediaAsset(id, SteamGridDbFileName(artwork));
                }
                ImportGameMediaFile(choice.Source!, destination, maximumWidth, token, maximumHeight);
                return new MediaAsset(id, Path.GetFileName(choice.Source));
            }
            catch (OperationCanceledException error) when (!token.IsCancellationRequested)
            {
                throw new InvalidDataException($"{label} could not be imported. SteamGridDB did not respond in time.", error);
            }
            catch (Exception error) when (IsArtworkError(error))
            {
                throw new InvalidDataException($"{label} could not be imported. {error.Message}", error);
            }
        }
    }

    private static void ImportGameMediaFile(string source, string destination, int? maximumImageWidth, CancellationToken token,
        int? maximumImageHeight = null)
    {
        if (maximumImageWidth == null && ThemeAudioImport.NeedsDecoding(source))
        {
            ThemeAudioImport.DecodeOgg(source, destination, token);
        }
        else
        {
            using var input = File.OpenRead(source);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
            }
        }
        token.ThrowIfCancellationRequested();
        if (maximumImageWidth is { } width)
        {
            using var picture = ReadBitmap(destination, width, maximumImageHeight);
        }
        else if (!ThemeMusicPlayer.CanOpen(destination))
        {
            throw new InvalidDataException("Windows could not open the audio file.");
        }
    }

    private sealed record GameMedia(MediaAsset Backdrop, MediaAsset Portrait, MediaAsset Logo, MediaAsset Icon, MediaAsset Music)
    {
        internal static GameMedia From(Game game) => new(
            new MediaAsset(game.CustomArtworkId, game.CustomArtworkFileName),
            new MediaAsset(game.CustomPortraitId, game.CustomPortraitFileName),
            new MediaAsset(game.CustomLogoId, game.CustomLogoFileName),
            new MediaAsset(game.CustomIconId, game.CustomIconFileName),
            new MediaAsset(game.ThemeMusicFile, game.ThemeMusicFileName));

        internal void Apply(Game game)
        {
            (game.CustomArtworkId, game.CustomArtworkFileName) = Backdrop;
            (game.CustomPortraitId, game.CustomPortraitFileName) = Portrait;
            (game.CustomLogoId, game.CustomLogoFileName) = Logo;
            (game.CustomIconId, game.CustomIconFileName) = Icon;
            (game.ThemeMusicFile, game.ThemeMusicFileName) = Music;
        }
    }

    private readonly record struct MediaAsset(string? Id, string? FileName);

    private readonly record struct MediaChoices(MediaChoice Backdrop, MediaChoice Portrait, MediaChoice Logo, MediaChoice Icon, MediaChoice Music)
    {
        internal bool HasChanges => Backdrop.Changed || Portrait.Changed || Logo.Changed || Icon.Changed || Music.Changed;
    }

    private readonly record struct MediaChoice(string? Source, bool Reset, SteamGridDbArtwork? Online = null, Uri? AudioAddress = null)
    {
        internal bool Changed => Source != null || AudioAddress != null || Reset;
    }
}
