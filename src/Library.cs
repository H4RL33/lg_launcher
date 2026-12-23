using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace LGLauncher
{
    [DataContract]
    internal sealed class Game
    {
        internal const int CenteredLogoPosition = 50;
        [DataMember] public string Id = Guid.NewGuid().ToString("N");
        [DataMember] public string Title { get; set; }
        [DataMember] public string Path;
        [DataMember(EmitDefaultValue = false)] public string WindowsAppId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string SetupTransferId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string SetupTransferFolder { get; set; }
        [DataMember(EmitDefaultValue = false)] public string SetupTransferOutcome { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool? SetupTransferAutoTitle { get; set; }
        [DataMember(EmitDefaultValue = false)] public GameArchiveRecord Archive { get; set; }
        [DataMember] public string Arguments = "";
        [DataMember] public int SteamId;
        [DataMember(EmitDefaultValue = false)] public Guid? CommunityGameId { get; set; }
        [DataMember(EmitDefaultValue = false)] public int CommunityGameSteamId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string ReviewPlaytimeSharingAccount { get; set; }
        [DataMember] public long PlaySeconds;
        [DataMember] public DateTime? LastPlayedUtc;
        [DataMember(EmitDefaultValue = false)] public GamePlaySegment[] RecentPlaySegments { get; internal set; }
        [DataMember] public List<string> CollectionIds = new List<string>();
        [DataMember(EmitDefaultValue = false)] public string CustomArtworkId;
        [DataMember(EmitDefaultValue = false)] public string CustomArtworkFileName { get; set; }
        [DataMember(EmitDefaultValue = false)] public string CustomPortraitId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string CustomPortraitFileName { get; set; }
        [DataMember(EmitDefaultValue = false)] public string CustomLogoId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string CustomLogoFileName { get; set; }
        [DataMember(EmitDefaultValue = false)] public string CustomIconId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string CustomIconFileName { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? RecentLogoPosition { get; set; }
        [DataMember(EmitDefaultValue = false)] public string ThemeMusicFile { get; set; }
        [DataMember(EmitDefaultValue = false)] public string ThemeMusicFileName { get; set; }
        [DataMember(EmitDefaultValue = false)] public ArtworkPosition ArtworkPosition;
        [DataMember(EmitDefaultValue = false)] public string CustomAccentColour { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<string> Genres { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool ManualGenres { get; set; }
        [DataMember(EmitDefaultValue = false)] public int GenreSteamId { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool SteamGenresComplete { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<string> SteamTags { get; set; }
        [DataMember(EmitDefaultValue = false)] public int TagSteamId { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<string> ManualTags { get; set; }
        [DataMember(EmitDefaultValue = false)] public RawgMetadata Rawg { get; set; }
        internal RawgMode RawgMode { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<string> Developers { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<string> Publishers { get; set; }
        [DataMember(EmitDefaultValue = false)] public int DetailsSteamId { get; set; }
        [DataMember(EmitDefaultValue = false)] public DateTime? ReleaseDate { get; set; }
        [DataMember(EmitDefaultValue = false)] public DateTime? AddedUtc { get; set; }
        [DataMember(EmitDefaultValue = false)] public GameScale Scale { get; set; }

        internal bool IsModded { get; set; }
        internal Guid? CurrentCommunityGameId => CommunityGameSteamId == SteamId ? CommunityGameId : null;
        internal int EffectiveRecentLogoPosition => Math.Clamp(RecentLogoPosition ?? CenteredLogoPosition, 0, 100);
        internal void RecordPlaytime(long seconds)
        {
            if (seconds <= 0) return;
            PlaySeconds = PlaySeconds > Int64.MaxValue - seconds ? Int64.MaxValue : PlaySeconds + seconds;
        }

        internal void RecordTrackedPlaytime(long seconds, DateTime endedUtc)
        {
            if (seconds <= 0) return;
            RecordPlaytime(seconds);
            if (CreateRecentPlaySegment(seconds, endedUtc) is not { } segment) return;
            RecentPlaySegments = GetRecentPlaySegments(endedUtc).Append(segment)
                .OrderBy(item => item.EndUtc).TakeLast(GamePlaySegment.MaximumCount).ToArray();
        }

        internal GamePlaySegment[] GetRecentPlaySegments(DateTime nowUtc)
        {
            var cutoff = GetRecentPlayCutoff(nowUtc);
            return (RecentPlaySegments ?? Array.Empty<GamePlaySegment>())
                .Where(item => item != null && item.EndUtc > cutoff && item.StartUtc < item.EndUtc &&
                    item.EndUtc <= nowUtc)
                .Select(item => item.StartUtc < cutoff ? item with { StartUtc = cutoff } : item)
                .ToArray();
        }

        internal long? RecentPlaySeconds(DateTime nowUtc, long currentSessionSeconds = 0)
        {
            var currentSegment = CreateRecentPlaySegment(currentSessionSeconds, nowUtc);
            if (RecentPlaySegments == null && currentSegment == null) return null;
            IEnumerable<GamePlaySegment> segments = GetRecentPlaySegments(nowUtc);
            if (currentSegment != null) segments = segments.Append(currentSegment);
            var time = TimeSpan.Zero;
            var countedThrough = GetRecentPlayCutoff(nowUtc);
            foreach (var segment in segments.OrderBy(item => item.StartUtc))
            {
                if (segment.EndUtc <= countedThrough) continue;
                var start = segment.StartUtc > countedThrough ? segment.StartUtc : countedThrough;
                time += segment.EndUtc - start;
                countedThrough = segment.EndUtc;
            }
            return (long)time.TotalSeconds;
        }

        private static GamePlaySegment CreateRecentPlaySegment(long seconds, DateTime endedUtc)
        {
            var cutoff = GetRecentPlayCutoff(endedUtc);
            var secondsWithinWindow = Math.Min(seconds, (long)(endedUtc - cutoff).TotalSeconds);
            return secondsWithinWindow > 0 ? new GamePlaySegment(endedUtc.AddSeconds(-secondsWithinWindow), endedUtc) : null;
        }

        private static DateTime GetRecentPlayCutoff(DateTime nowUtc) =>
            nowUtc.Ticks <= GamePlaySegment.Window.Ticks ? DateTime.MinValue : nowUtc - GamePlaySegment.Window;

        internal static bool TryParsePlaytime(string hoursText, string minutesText, out long seconds)
        {
            seconds = 0;
            if (!Int64.TryParse(hoursText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
                !Int32.TryParse(minutesText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
                minutes > 59 || hours > (Int64.MaxValue - minutes * 60) / 3600)
                return false;
            seconds = hours * 3600 + minutes * 60;
            return true;
        }

        internal bool HasSteamDetails => SteamId > 0 && SteamId == DetailsSteamId;
        private RawgDetails UnmatchedDetails => SteamId <= 0 && UsesRawg ? Rawg.Details : null;
        internal IEnumerable<string> DeveloperNames => (HasSteamDetails ? Developers : UnmatchedDetails?.Developers) ?? Enumerable.Empty<string>();
        internal IEnumerable<string> PublisherNames => (HasSteamDetails ? Publishers : UnmatchedDetails?.Publishers) ?? Enumerable.Empty<string>();
        internal DateTime? MetadataReleaseDate => HasSteamDetails ? ReleaseDate : UnmatchedDetails?.Released;
        internal bool WantsRawg => RawgMode == RawgMode.Preferred || RawgMode == RawgMode.Fallback && SteamId <= 0;
        internal bool UsesRawg => WantsRawg && Rawg is { Id: > 0 } &&
            String.Equals(Title, Rawg.Title, StringComparison.OrdinalIgnoreCase);
        internal IEnumerable<string> StoreTagNames => UsesRawg && Rawg.Tags?.Count > 0 ? Rawg.Tags : SteamTagsFor();
        internal IEnumerable<string> TagNames => ManualTags ?? StoreTagNames;
        internal IEnumerable<string> GenreNames => !ManualGenres && UsesRawg && Rawg.Genres?.Count > 0
            ? Rawg.Genres : Genres ?? Enumerable.Empty<string>();

        internal bool HasSteamTags { get { return SteamId > 0 && TagSteamId == SteamId && SteamTags != null; } }

        internal IEnumerable<string> SteamTagsFor()
        {
            return HasSteamTags ? SteamTags : Enumerable.Empty<string>();
        }
    }

    [DataContract]
    internal sealed record GamePlaySegment([property: DataMember] DateTime StartUtc, [property: DataMember] DateTime EndUtc)
    {
        internal const int MaximumCount = 4096;
        internal static readonly TimeSpan Window = TimeSpan.FromDays(14);
    }

    internal enum GameScale { Unspecified, Indie, AA, AAA }

    internal enum ArchiveAlgorithm { Lzma2, ZStandard }

    internal enum ArchiveEffort { Fast, Balanced, Maximum }

    [DataContract]
    internal sealed record GameArchiveRecord
    {
        [DataMember] public string File { get; init; }
        [DataMember] public string InstallRoot { get; init; }
        [DataMember(EmitDefaultValue = false)] public Guid? ModInstallationId { get; init; }
        [DataMember(EmitDefaultValue = false)] public ArchiveAlgorithm? Algorithm { get; init; }
        [DataMember(EmitDefaultValue = false)] public long? OriginalSize { get; init; }
        [DataMember(EmitDefaultValue = false)] public string AccessControlDigest { get; init; }
        [DataMember(EmitDefaultValue = false)] public bool UseCurrentOwner { get; init; }
    }

    [DataContract]
    internal sealed class ArtworkPosition
    {
        public const double MinimumZoom = 1;
        public const double MaximumZoom = 4;
        [DataMember] public double X;
        [DataMember] public double Y;
        [DataMember(EmitDefaultValue = false)] public double Zoom = MinimumZoom;

        public static double ClampZoom(double zoom)
        {
            return Double.IsNaN(zoom) ? MinimumZoom : Math.Max(MinimumZoom, Math.Min(MaximumZoom, zoom));
        }
    }

    [DataContract]
    internal sealed class GameCollection
    {
        [DataMember] public string Id = Guid.NewGuid().ToString("N");
        [DataMember] public string Name;
        [DataMember(EmitDefaultValue = false)] public List<string> GenreFilters { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool MatchAnyGenre { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<CollectionRule> Rules { get; set; }
        [DataMember(EmitDefaultValue = false)] public string IconName { get; set; }
        [DataMember(EmitDefaultValue = false)] public DateTime? CreatedUtc { get; set; }

        public bool IsDynamic { get { return (Rules != null ? Rules.Count : GenreFilters == null ? 0 : GenreFilters.Count) > 0; } }

        public IEnumerable<CollectionRule> EffectiveRules()
        {
            return Rules ?? (GenreFilters ?? Enumerable.Empty<string>())
                .Select(genre => new CollectionRule
                {
                    Attribute = CollectionAttribute.Genre, Operator = CollectionOperator.Is, Qualifier = genre
                });
        }

        public bool Includes(Game game)
        {
            if (!IsDynamic) return game.CollectionIds.Contains(Id);
            if (Rules != null)
                return MatchAnyGenre
                    ? Rules.Any(rule => rule != null && rule.Matches(game))
                    : Rules.All(rule => rule != null && rule.Matches(game));
            var genres = game.GenreNames;
            return MatchAnyGenre
                ? GenreFilters.Any(genre => genres.Contains(genre, StringComparer.OrdinalIgnoreCase))
                : GenreFilters.All(genre => genres.Contains(genre, StringComparer.OrdinalIgnoreCase));
        }
    }

    internal enum CollectionAttribute { Genre, SteamTag, Developer, Publisher, Modded, Scale, ReleaseYear }
    internal enum CollectionOperator { Is, IsNot, Contains, Before, After, Between }

    [DataContract]
    internal sealed class CollectionRule
    {
        [DataMember] public CollectionAttribute Attribute { get; set; }
        [DataMember] public CollectionOperator Operator { get; set; }
        [DataMember] public string Qualifier { get; set; }
        [DataMember(EmitDefaultValue = false)] public string EndYear { get; set; }

        internal static bool TryYear(string value, out int year) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out year) &&
            value.Length == 4 && year >= 1000;

        internal bool Matches(Game game)
        {
            if (String.IsNullOrWhiteSpace(Qualifier)) return false;
            IEnumerable<string> values;
            switch (Attribute)
            {
                case CollectionAttribute.ReleaseYear:
                    if (game.MetadataReleaseDate is not DateTime date || !TryYear(Qualifier, out var start)) return false;
                    return Operator switch
                    {
                        CollectionOperator.Is => date.Year == start,
                        CollectionOperator.Before => date.Year < start,
                        CollectionOperator.After => date.Year > start,
                        CollectionOperator.Between => date.Year >= start && TryYear(EndYear, out var end) && date.Year <= end,
                        _ => false
                    };
                case CollectionAttribute.Genre:
                    if (game.Genres == null && !game.GenreNames.Any()) return false;
                    values = game.GenreNames;
                    break;
                case CollectionAttribute.SteamTag:
                    if (!game.HasSteamTags && !game.StoreTagNames.Any()) return false;
                    values = game.StoreTagNames;
                    break;
                case CollectionAttribute.Developer:
                    values = game.DeveloperNames;
                    if (!values.Any()) return false;
                    break;
                case CollectionAttribute.Publisher:
                    values = game.PublisherNames;
                    if (!values.Any()) return false;
                    break;
                case CollectionAttribute.Modded:
                    values = new[] { game.IsModded ? "Yes" : "No" };
                    break;
                case CollectionAttribute.Scale:
                    values = new[] { game.Scale.ToString() };
                    break;
                default:
                    return false;
            }

            var qualifier = Qualifier.Trim();
            switch (Operator)
            {
                case CollectionOperator.Is: return values.Contains(qualifier, StringComparer.OrdinalIgnoreCase);
                case CollectionOperator.IsNot: return !values.Contains(qualifier, StringComparer.OrdinalIgnoreCase);
                case CollectionOperator.Contains:
                    return values.Any(value => value != null && value.IndexOf(qualifier, StringComparison.OrdinalIgnoreCase) >= 0);
                default: return false;
            }
        }
    }

    internal enum ReleaseChannel { Stable, Next, Hotfix }

    [DataContract]
    internal sealed class LauncherPreferences
    {
        internal static readonly (int Days, int Months)[] RecentlyPlayedChoices =
            [(7, 0), (14, 0), (0, 1), (0, 3), (0, 6), (0, 12)];
        internal const int DefaultDownloadBlurStrength = 50;
        internal static readonly int[] DownloadBlurStrengthChoices = [25, 50, 75, 100];

        [DataMember(EmitDefaultValue = false)] public bool OptimizeFetchedArtwork { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<ArtworkEncoding> ArtworkEncodings { get; set; }
        [DataMember(EmitDefaultValue = false)] public string SteamGridDbKeyBlob { get; set; }
        [DataMember(EmitDefaultValue = false)] public string RawgKeyBlob { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool PreferRawg { get; set; }
        [DataMember] public string InterfaceFont { get; set; }
        [DataMember(EmitDefaultValue = false)] public int InterfaceFontSize { get; set; }
        [DataMember(EmitDefaultValue = false)] public int InterfaceScalePercent { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableTranslucency { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableContextMenuTranslucency { get; set; }
        [DataMember(EmitDefaultValue = false)] public string DefaultAccentColour { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableArtworkAccent { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool ReduceMotion { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableArtworkShift { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool EnableArtworkDepth { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool ReconstructArtworkBackground { get; set; }
        [DataMember] public bool UseGameLogos { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool PlayThemeMusic { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? ThemeMusicVolume { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool NormalizeThemeMusic { get; set; }
        [DataMember(EmitDefaultValue = false)] public string ThemeMusicLoudness { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? ThemeMusicStartDelay { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? ThemeMusicFadeIn { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? ThemeMusicFadeOut { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool EnableThemeMusicReverb { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? ThemeMusicReverbStrength { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool EnableThemeMusicVisualizer { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? ThemeMusicVisualizerStrength { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisablePlaytimeTracking { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableSocialTools { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableSocialActivitySharing { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HideTilePlaytime { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HomeReadyToPlayOnly { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HideTileModIndicator { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HideTileArchiveIndicator { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableDownloadArtworkBlur { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? DownloadArtworkBlurStrength { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? TileColumns { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? TileMinimumWidth { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? CollectionTileColumns { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? CollectionTileMinimumWidth { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool FriendlyLaunchDates { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Colourway { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? WidgetRadius { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? WidgetShadowStrength { get; set; }
        [DataMember] public bool ShowStoreTags { get; set; }
        [DataMember] public bool ShowRecentRss { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? RecentlyPlayedMonths { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? RecentlyPlayedDays { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool StartWithSystem { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool StartMinimised { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool CloseToTray { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool CloseWhenGameLaunched { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableHardwareRendering { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool SetProcessPriority { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool EnableLooseyOverlay { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableCaptureShutterSound { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool AutomaticUpdates { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool UsePreviewUpdates { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool UseHotfixUpdates { get; set; }

        internal ReleaseChannel UpdateChannel
        {
            get => UseHotfixUpdates ? ReleaseChannel.Hotfix : UsePreviewUpdates ? ReleaseChannel.Next : ReleaseChannel.Stable;
            set
            {
                UseHotfixUpdates = value == ReleaseChannel.Hotfix;
                UsePreviewUpdates = value == ReleaseChannel.Next;
            }
        }
        [DataMember(EmitDefaultValue = false)] public bool DisableContributionReminders { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool AlwaysOpenMagnetLinks { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableWebAdBlocker { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableWebPopupBlocking { get; set; }
        [DataMember(EmitDefaultValue = false)] public string WebHomepage { get; set; }
        [DataMember(EmitDefaultValue = false)] public string WebSearchEngine { get; set; }
        [DataMember(EmitDefaultValue = false)] public string WebSearchTemplate { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool DisableWebDht { get; set; }
        [DataMember(EmitDefaultValue = false)] public string WebTorrentBindAddress { get; set; }
        [DataMember(EmitDefaultValue = false)] public string WebTorrentProtocol { get; set; }
        [DataMember(EmitDefaultValue = false)] public double? WebTorrentStopRatio { get; set; }
        [DataMember(EmitDefaultValue = false)] public int WebTorrentDownloadKiB { get; set; }
        [DataMember(EmitDefaultValue = false)] public int WebTorrentUploadKiB { get; set; }
        [DataMember(EmitDefaultValue = false)] public string ArchiveDirectory { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool ArchiveInPlace { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool ArchiveUseCurrentOwner { get; set; }
        [DataMember(EmitDefaultValue = false)] public int ArchiveMemoryMiB { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool PauseArchivesDuringGameplay { get; set; }
        [DataMember(EmitDefaultValue = false)] public ArchiveAlgorithm? ArchiveAlgorithm { get; set; }
        [DataMember(EmitDefaultValue = false)] public ArchiveEffort? ArchiveEffort { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool PauseTransfersDuringGameplay { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HideWebSingleTab { get; set; }
        [DataMember(EmitDefaultValue = false)] public string WebDownloadsDirectory { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool OpenRssLinksInInternalBrowser { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool OpenRssTransfersInternally { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HideWebHiddenFiles { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HideWebFileExtensions { get; set; }
        [DataMember(EmitDefaultValue = false)] public int RssRefreshMinutes { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<RssSubscription> RssFeeds { get; set; }

        public LauncherPreferences() { UseGameLogos = ShowStoreTags = ShowRecentRss = true; }

        internal int EffectiveDownloadBlurStrength =>
            DownloadArtworkBlurStrength is { } strength && DownloadBlurStrengthChoices.Contains(strength)
                ? strength : DefaultDownloadBlurStrength;

        internal (int Days, int Months) RecentlyPlayedWindow
        {
            get
            {
                if (RecentlyPlayedMonths is not (>= 1 and <= 12)) return RecentlyPlayedDays == 7 ? (7, 0) : (14, 0);
                return RecentlyPlayedChoices.Where(choice => choice.Months > 0)
                    .MinBy(choice => Math.Abs(choice.Months - RecentlyPlayedMonths.Value));
            }
            set
            {
                RecentlyPlayedDays = value.Days == 7 ? 7 : null;
                RecentlyPlayedMonths = value.Months > 0 ? value.Months : null;
            }
        }

        [OnDeserializing]
        private void SetDefaults(StreamingContext context) { UseGameLogos = ShowStoreTags = ShowRecentRss = true; }
    }

    [DataContract]
    internal sealed class RssSubscription
    {
        [DataMember] public Guid Id { get; set; }
        [DataMember] public string Location { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Name { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool IsFile { get; set; }
        [DataMember] public bool Enabled { get; set; }
    }

    [DataContract]
    internal sealed record ArtworkEncoding(
        [property: DataMember] string Folder,
        [property: DataMember] string Format,
        [property: DataMember] int Quality,
        [property: DataMember] string Resolution);

    [DataContract]
    internal sealed record LibraryDirectory(
        [property: DataMember] string Path,
        [property: DataMember(EmitDefaultValue = false)] string Nickname = null,
        [property: DataMember(EmitDefaultValue = false)] bool IsArchive = false);

    [DataContract]
    internal sealed class Library
    {
        [DataMember] public bool UsageNoticeAccepted;
        [DataMember(EmitDefaultValue = false)] public long GameReturns { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<SocialGameOutboxEntry> SocialGameOutbox { get; set; }
        [DataMember] public LauncherPreferences Preferences = new LauncherPreferences();
        [DataMember] public string Folder;
        [DataMember(EmitDefaultValue = false)] public List<LibraryDirectory> Libraries = new();
        [DataMember] public List<Game> Games = new List<Game>();
        [DataMember] public List<GameCollection> Collections = new List<GameCollection>();
        [DataMember] public List<string> IgnoredPaths = new List<string>();

        internal IEnumerable<string> GameFolders => Libraries.Where(item => !item.IsArchive).Select(item => item.Path);

        internal void SetLibraries(List<LibraryDirectory> directories)
        {
            Libraries = directories;
            // Older launchers and single-folder pickers still read the two defaults.
            Folder = GameFolders.FirstOrDefault();
            Preferences.ArchiveDirectory = directories.FirstOrDefault(item => item.IsArchive)?.Path;
        }

        internal void LoadLibraries()
        {
            var directories = new List<LibraryDirectory>();
            var gamePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var archivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Include(LibraryDirectory entry)
            {
                if (entry == null || !Path.IsPathFullyQualified(entry.Path ?? "") || entry.Path.Contains('\0')) return;
                try
                {
                    var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry.Path));
                    var paths = entry.IsArchive ? archivePaths : gamePaths;
                    if (paths.Add(path)) directories.Add(entry);
                }
                catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException) { }
            }

            if (Libraries == null || Libraries.Count == 0)
            {
                Include(new(Folder));
                Include(new(Preferences.ArchiveDirectory, IsArchive: true));
            }
            else
            {
                foreach (var entry in Libraries) Include(entry);
            }

            // Import legacy destinations once. An explicitly removed directory stays removed.
            if (Libraries == null)
            {
                foreach (var game in Games)
                {
                    if (game.Archive?.File is not { } file || !Path.IsPathFullyQualified(file)) continue;
                    var folder = Path.GetDirectoryName(file);
                    if (!String.Equals(folder, Path.GetDirectoryName(game.Archive.InstallRoot), StringComparison.OrdinalIgnoreCase))
                        Include(new(folder, IsArchive: true));
                }
            }
            SetLibraries(directories);
        }

        internal IEnumerable<Game> RecentlyPlayed(DateTime nowUtc)
        {
            var (days, months) = Preferences.RecentlyPlayedWindow;
            var cutoff = months > 0 ? nowUtc.AddMonths(-months) : nowUtc.AddDays(-days);
            return Games.Where(game => game.LastPlayedUtc >= cutoff && game.LastPlayedUtc <= nowUtc)
                .OrderByDescending(game => game.LastPlayedUtc).ThenBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase);
        }
    }

    [DataContract]
    internal sealed class SocialGameOutboxEntry
    {
        [DataMember] public string Recipient { get; set; }
        [DataMember] public string GameId { get; set; }
        [DataMember] public string Kind { get; set; }
        [DataMember] public int SteamAppId { get; set; }
        [DataMember] public DateTime CreatedUtc { get; set; }
    }

    internal sealed class LibraryStore
    {
        private readonly string file;
        private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(Library));
        private bool loadedBackup;
        public string ArtworkDirectory { get; private set; }

        public LibraryStore(string directory)
        {
            file = Path.Combine(directory, "library.json");
            ArtworkDirectory = Path.Combine(directory, "artwork");
        }

        internal Library ReadRecoveryCopy()
        {
            var backup = file + ".bak";
            try { File.GetAttributes(backup); }
            catch (FileNotFoundException) { return new Library(); }
            return Read(backup) ?? throw new IOException("The backup could not be checked for saved media.");
        }

        public string CustomArtworkPath(string artworkId)
        {
            Guid parsed;
            return Guid.TryParseExact(artworkId, "N", out parsed)
                ? Path.Combine(ArtworkDirectory, "custom", parsed.ToString("N") + ".img")
                : null;
        }

        public string ThemeMusicPath(string fileName)
        {
            if (fileName == null || (fileName.Length != 36 && fileName.Length != 37)) return null;
            var extension = fileName.Substring(32);
            Guid id;
            return (extension == ".mp3" || extension == ".wav" || extension == ".opus") &&
                Guid.TryParseExact(fileName.Substring(0, 32), "N", out id) &&
                fileName == id.ToString("N") + extension
                ? Path.Combine(Path.GetDirectoryName(file), "music", fileName)
                : null;
        }

        public Library Load()
        {
            var primary = Read(file);
            var library = primary ?? Read(file + ".bak");
            loadedBackup = primary == null && library != null;
            if (library == null)
            {
                if (File.Exists(file) || File.Exists(file + ".bak"))
                    throw new IOException("The library and its backup could not be read. Your files are still in " + Path.GetDirectoryName(file) + ".");
                return new Library();
            }
            library.Games = library.Games ?? new List<Game>();
            library.Collections = library.Collections ?? new List<GameCollection>();
            library.IgnoredPaths = library.IgnoredPaths ?? new List<string>();
            library.Preferences = library.Preferences ?? new LauncherPreferences();
            library.LoadLibraries();
            foreach (var game in library.Games)
            {
                game.CollectionIds = game.CollectionIds ?? new List<string>();
                var position = game.ArtworkPosition;
                if (position != null && !(position.X >= 0 && position.X <= 1 && position.Y >= 0 && position.Y <= 1))
                    game.ArtworkPosition = null;
                else if (position != null)
                    position.Zoom = ArtworkPosition.ClampZoom(position.Zoom);
            }
            return library;
        }

        private Library Read(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                Library library;
                using (var stream = File.OpenRead(path))
                    library = (Library)serializer.ReadObject(stream);
                if (library == null || HasNullRecord(library.Games) || HasNullRecord(library.Collections) ||
                    (library.Preferences != null && HasNullRecord(library.Preferences.RssFeeds)))
                    return null;
                return library;
            }
            catch (SerializationException) { return null; }
        }

        private static bool HasNullRecord<T>(List<T> records) where T : class
        {
            return records != null && records.Contains(null);
        }

        public void Save(Library library)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temporary = file + ".tmp";
            using (var stream = File.Create(temporary))
            {
                serializer.WriteObject(stream, library);
                stream.Flush(true);
            }
            // The primary was unusable when we loaded the backup. Keep that backup until a good primary is saved.
            if (File.Exists(file)) File.Replace(temporary, file, loadedBackup ? null : file + ".bak");
            else File.Move(temporary, file);
            loadedBackup = false;
        }
    }

    internal sealed class Discovery
    {
        public string Title { get; private set; }
        public string Path { get; private set; }

        private Discovery(string title, string path)
        {
            Title = title;
            Path = path;
        }

        internal Discovery WithPath(string path) => new Discovery(Title, path);

        public static List<Discovery> Scan(string root, CancellationToken token, Func<string, bool> excludePath = null)
        {
            var games = new List<Discovery>();
            root = new DirectoryInfo(root).FullName.TrimEnd(System.IO.Path.DirectorySeparatorChar);
            var folders = new Stack<Tuple<string, string>>();
            folders.Push(Tuple.Create(root + System.IO.Path.DirectorySeparatorChar, (string)null));
            while (folders.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var folder = folders.Pop();
                if (excludePath != null && excludePath(folder.Item1)) continue;
                try
                {
                    foreach (var path in Directory.EnumerateFiles(folder.Item1))
                    {
                        token.ThrowIfCancellationRequested();
                        if (!GameSessions.IsLaunchFile(path)) continue;
                        if (excludePath != null && excludePath(path)) continue;
                        var name = System.IO.Path.GetFileNameWithoutExtension(path);
                        if (Regex.IsMatch(name, @"^(unins|unitycrashhandler|crashreport|crashpad|vc_redist|vcredist|dxsetup|easyanticheat).*|^(setup|install|uninstall|updater|repair)([-_. ].*|\d*)$", RegexOptions.IgnoreCase)) continue;
                        games.Add(new Discovery(folder.Item2 ?? FriendlyName(name), path));
                    }
                    foreach (var path in Directory.EnumerateDirectories(folder.Item1))
                    {
                        token.ThrowIfCancellationRequested();
                        var name = System.IO.Path.GetFileName(path);
                        if (name.StartsWith(".") || Regex.IsMatch(name, @"^(\$Recycle\.Bin|System Volume Information|_CommonRedist|Redist|__Installer|EasyAntiCheat)$", RegexOptions.IgnoreCase)) continue;
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                        folders.Push(Tuple.Create(path, folder.Item2 ?? FriendlyName(name)));
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            return games.OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(game => game.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static string FriendlyName(string name)
        {
            return Regex.Replace(Regex.Replace(name.Replace('_', ' '), @"[- ]Win(32|64)(-Shipping)?$|\.exe$", "", RegexOptions.IgnoreCase),
                                 @"(?<=\p{Ll})(?=\p{Lu})", " ").Trim();
        }
    }

    internal sealed class LibraryWatcher : IDisposable
    {
        private readonly FileSystemWatcher watcher;
        private readonly Timer debounce;
        private volatile bool disposed;
        public event Action Changed;

        public LibraryWatcher(string folder)
        {
            debounce = new Timer(_ => { var handler = Changed; if (!disposed && handler != null) handler(); });
            watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
            };
            watcher.Created += OnChange;
            watcher.Deleted += OnChange;
            watcher.Renamed += OnChange;
            watcher.Error += (sender, args) => Schedule();
        }

        public void Start() { watcher.EnableRaisingEvents = true; }

        private void OnChange(object sender, FileSystemEventArgs args)
        {
            // Dotted directory names can contain newly added games too.
            var renamed = args as RenamedEventArgs;
            if (args.ChangeType == WatcherChangeTypes.Deleted || Directory.Exists(args.FullPath) ||
                GameSessions.IsLaunchFile(args.FullPath) ||
                (renamed != null && GameSessions.IsLaunchFile(renamed.OldFullPath))) Schedule();
        }

        private void Schedule()
        {
            if (disposed) return;
            try { debounce.Change(750, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            disposed = true;
            watcher.Dispose();
            debounce.Dispose();
        }
    }
}
