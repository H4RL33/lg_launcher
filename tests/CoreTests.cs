using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using LGLauncher;

internal static class CoreTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    private static async Task VerifyRawg()
    {
        using var transport = new HttpClient(new RawgFixture());
        var rawg = new RawgClient(transport);
        var console = await rawg.SearchAsync("Bloodborne", "test-key", CancellationToken.None);
        Check(console.Length == 2 && console[0].Metadata.Name == "Bloodborne" &&
            RawgClient.ExactMatch(console, "Bloodborne")?.Id == 10, "RAWG ranks a console game above its expansion");
        var matches = await rawg.SearchAsync("First & Last", "test-key", CancellationToken.None);
        var match = RawgClient.ExactMatch(matches, "FIRST & LAST");
        Check(matches.First().Metadata.Id == 7, "RAWG ranks the exact title ahead of sequels");
        Check(match?.Id == 7 && match.Genres.SequenceEqual(["Racing"]) && match.Tags.SequenceEqual(["Arcade"]),
            "RAWG picks the unique full title, deduplicates names and filters translated tags");
        Check(RawgClient.ExactMatch(matches.Concat(matches), "First & Last") == null &&
            RawgClient.ExactMatch(matches, "First") == null, "RAWG rejects ambiguous and partial automatic matches");
        var game = new Game { Title = "First & Last", Rawg = match, RawgMode = RawgMode.Fallback };
        var rule = new CollectionRule { Attribute = CollectionAttribute.SteamTag, Qualifier = "Arcade" };
        Check(rule.Matches(game) && new CollectionRule { Qualifier = "Racing" }.Matches(game) && !game.HasSteamTags,
            "RAWG supplies both rules for an unmatched game without creating a Steam association");
        game.Rawg = await rawg.WithDetailsAsync(match!, "test-key", CancellationToken.None);
        var developer = new CollectionRule { Attribute = CollectionAttribute.Developer, Qualifier = "Second Studio" };
        var publisher = new CollectionRule { Attribute = CollectionAttribute.Publisher, Qualifier = "Fixture Press" };
        var year = new CollectionRule
        {
            Attribute = CollectionAttribute.ReleaseYear, Operator = CollectionOperator.Between,
            Qualifier = "2010", EndYear = "2014"
        };
        Check(developer.Matches(game) && publisher.Matches(game) && year.Matches(game) &&
            game.MetadataReleaseDate == new DateTime(2014, 3, 21), "Unmatched RAWG details support developer, publisher and year ranges");
        game.RawgMode = RawgMode.Disabled;
        Check(!developer.Matches(game) && !publisher.Matches(game) && !year.Matches(game), "Removing RAWG hides cached details");
        game.RawgMode = RawgMode.Fallback;
        game.SteamId = game.TagSteamId = 3;
        game.SteamTags = ["Fast"];
        game.Genres = ["Action"];
        Check(!rule.Matches(game) && game.TagNames.Single() == "Fast" && game.GenreNames.Single() == "Action",
            "Steam takes precedence when a fallback game gains a Steam match");
        game.RawgMode = RawgMode.Preferred;
        Check(!developer.Matches(game) && !publisher.Matches(game) && !year.Matches(game),
            "A Steam association supersedes RAWG details even when RAWG supplies genres and tags");
        Check(rule.Matches(game) && game.GenreNames.Single() == "Racing", "RAWG can replace Steam as the preferred provider");
        game.Title = "Another game";
        Check(!rule.Matches(game), "Renaming a title invalidates the old RAWG match");
        game.Title = match!.Title;
        game.ManualGenres = true;
        game.ManualTags = ["Personal"];
        Check(game.TagNames.Single() == "Personal" && game.GenreNames.Single() == "Action",
            "Manual tags and genres take precedence over RAWG");
    }

    private sealed class RawgFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Query.Contains("search=Bloodborne") && !request.RequestUri.Query.Contains("platforms="))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"results":[{"id":11,"name":"Bloodborne: The Old Hunters"},{"id":10,"name":"Bloodborne","platforms":[{"platform":{"name":"PlayStation 4"}}]}]}
                        """)
                });
            if (request.RequestUri!.AbsolutePath == "/api/games/7")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"id":7,"released":"2014-03-21","developers":[{"name":"First Studio"},{"name":"Second Studio"}],
                        "publishers":[{"name":"Fixture Press"}]}
                        """)
                });
            Check(request.RequestUri is { Scheme: "https", Host: "api.rawg.io", AbsolutePath: "/api/games" } url &&
                url.Query.Contains("search=First%20%26%20Last") && url.Query.Contains("key=test-key") && !url.Query.Contains("platforms="),
                "RAWG searches across platforms and encodes the search term");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"results":[{"id":2,"name":"First & Last 2"},{"id":7,"name":"First & Last",
                    "genres":[{"name":"Racing"},{"name":"racing"}],
                    "tags":[{"name":"Arcade","language":"eng"},{"name":"Other","language":"rus"}]}]}
                    """)
            });
        }
    }

    private static async Task VerifySteamGridDb()
    {
        var handler = new SteamGridDbFixture();
        using var transport = new HttpClient(handler);
        var service = new SteamGridDbClient(transport);
        var matches = await service.SearchAsync("Fixture / Edition", "fixture-key", CancellationToken.None);
        Check(matches.Single().Name == "Fixture", "SteamGridDB resolves a title for manual confirmation");
        var artwork = await service.ArtworkAsync(SteamGridDbKind.Portrait, 620, true, "fixture-key", CancellationToken.None);
        Check(artwork.Select(item => item.Id).SequenceEqual(new[] { 2, 1 }),
            "SteamGridDB puts the highest score first and excludes landscapes and untrusted image URLs");
        Check(SteamGridDbClient.OrderArtwork(artwork, largest: true).First().Id == 1,
            "SteamGridDB can sort the same results by resolution");
        foreach (var (id, useSteamId) in new[] { (620, true), (12, false) })
        {
            var icons = await service.ArtworkAsync(SteamGridDbKind.Icon, id, useSteamId, "fixture-key", CancellationToken.None);
            Check(icons.Select(item => item.Id).SequenceEqual(new[] { 6, 5 }),
                $"SteamGridDB lists square icons by {(useSteamId ? "Steam App ID" : "title match")}");
        }
        await using var image = new MemoryStream();
        await service.CopyImageAsync(artwork[0].Image, image, 4, CancellationToken.None);
        Check(image.Length == 4 && handler.ImageRequests == 1, "SteamGridDB fetches images without forwarding the API key");
        try
        {
            await service.CopyImageAsync(artwork[0].Image, Stream.Null, 3, CancellationToken.None);
            Check(false, "An oversized SteamGridDB image must be rejected");
        }
        catch (InvalidDataException)
        {
            Check(true, "SteamGridDB enforces the encoded image size limit");
        }
    }

    private sealed class SteamGridDbFixture : HttpMessageHandler
    {
        public int ImageRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Missing request URI.");
            if (uri.Host is "cdn.steamgriddb.com" or "cdn2.steamgriddb.com")
            {
                if (request.Headers.Authorization != null) throw new InvalidOperationException("The API key reached the image CDN.");
                ImageRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("test") });
            }
            if (!Equals(request.Headers.Authorization, new AuthenticationHeaderValue("Bearer", "fixture-key")))
                throw new InvalidOperationException("The API request did not carry the SteamGridDB key.");
            var json = uri.AbsolutePath switch
            {
                "/api/v2/search/autocomplete/Fixture%20%2F%20Edition" => """{"success":true,"data":[{"id":12,"name":"Fixture"}]}""",
                "/api/v2/grids/steam/620" => """
                    {"success":true,"data":[
                      {"id":1,"score":4,"width":600,"height":900,"url":"https://cdn.steamgriddb.com/grid/one.png","thumb":"https://cdn.steamgriddb.com/thumb/one.png"},
                      {"id":2,"score":8,"width":400,"height":600,"url":"https://cdn2.steamgriddb.com/grid/two.png","thumb":"https://cdn2.steamgriddb.com/thumb/two.png"},
                      {"id":3,"score":99,"width":920,"height":430,"url":"https://cdn.steamgriddb.com/grid/wide.png","thumb":"https://cdn.steamgriddb.com/thumb/wide.png"},
                      {"id":4,"score":88,"width":600,"height":900,"url":"https://cdn2.steamgriddb.com.example.com/untrusted.png","thumb":"https://cdn2.steamgriddb.com/thumb/bad.png"}
                    ]}
                    """,
                "/api/v2/icons/steam/620" or "/api/v2/icons/game/12" => """
                    {"success":true,"data":[
                      {"id":5,"score":3,"width":256,"height":256,"url":"https://cdn2.steamgriddb.com/icon/one.png","thumb":"https://cdn2.steamgriddb.com/thumb/one.png"},
                      {"id":6,"score":7,"width":128,"height":128,"url":"https://cdn2.steamgriddb.com/icon/two.ico","thumb":"https://cdn2.steamgriddb.com/thumb/two.png"},
                      {"id":7,"score":99,"width":640,"height":360,"url":"https://cdn2.steamgriddb.com/icon/wide.png","thumb":"https://cdn2.steamgriddb.com/thumb/wide.png"}
                    ]}
                    """,
                _ => throw new InvalidOperationException("Unexpected SteamGridDB request URI.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    private static void VerifyArchiveProfile(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "archive-profile")).FullName;
        var file = Path.Combine(directory, "library.json");
        File.WriteAllText(file, """
            {"Games":[{"Id":"archived-game","Title":"Fixture","Path":"C:/Games/Fixture/game.exe",
            "Archive":{"File":"D:/Archives/fixture.tar.xz","InstallRoot":"C:/Games/Fixture"}}],
            "Preferences":{"ArchiveDirectory":"D:/Archives","ArchiveAlgorithm":1,"ArchiveEffort":2}}
            """);
        var store = new LibraryStore(directory);
        var library = store.Load();
        var game = library.Games[0];
        Check(game.Archive.Algorithm == null && game.Archive.OriginalSize == null && game.Archive.AccessControlDigest == null &&
            !game.Archive.UseCurrentOwner && !library.Preferences.ArchiveInPlace && !library.Preferences.ArchiveUseCurrentOwner &&
            library.Preferences.ArchiveMemoryMiB == 0,
            "Older archives can be detected from their headers and keep their saved destination defaults");
        game.Archive = game.Archive with
        {
            Algorithm = ArchiveAlgorithm.Lzma2,
            OriginalSize = 150L * 1024 * 1024 * 1024,
            AccessControlDigest = new string('a', 64),
            UseCurrentOwner = true
        };
        library.Preferences.ArchiveInPlace = true;
        library.Preferences.ArchiveUseCurrentOwner = true;
        library.Preferences.ArchiveMemoryMiB = 4096;
        store.Save(library);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        var data = json.RootElement;
        Check(data.GetProperty("Games")[0].TryGetProperty("Archive", out var archive) &&
            archive.GetProperty("InstallRoot").GetString() == "C:/Games/Fixture" &&
            archive.GetProperty("File").GetString() == "D:/Archives/fixture.tar.xz" &&
            archive.GetProperty("Algorithm").GetInt32() == 0 &&
            archive.GetProperty("OriginalSize").GetInt64() == game.Archive.OriginalSize &&
            archive.GetProperty("AccessControlDigest").GetString() == game.Archive.AccessControlDigest &&
            archive.GetProperty("UseCurrentOwner").GetBoolean(),
            "Archive profile retains the completed archive and original install across saves");
        var preferences = data.GetProperty("Preferences");
        Check(preferences.GetProperty("ArchiveDirectory").GetString() == "D:/Archives" &&
            preferences.GetProperty("ArchiveAlgorithm").GetInt32() == 1 &&
            preferences.GetProperty("ArchiveEffort").GetInt32() == 2 &&
            preferences.GetProperty("ArchiveInPlace").GetBoolean() &&
            preferences.GetProperty("ArchiveUseCurrentOwner").GetBoolean() && store.Load().Preferences.ArchiveUseCurrentOwner &&
            preferences.GetProperty("ArchiveMemoryMiB").GetInt32() == 4096 && store.Load().Preferences.ArchiveMemoryMiB == 4096,
            "Archive directory, algorithm, effort, location and owner defaults persist independently");
    }

    private sealed class SteamImageResponse : HttpMessageHandler
    {
        public byte[] Image = "undecodable artwork"u8.ToArray();
        public string Metadata { get; set; } = "{}";
        public string AppInfo { get; set; }
        public string CommunityPage { get; set; }
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri);
            if (AppInfo != null)
            {
                if (request.RequestUri.Host == "api.steamcmd.net")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AppInfo) });
                if (request.RequestUri.Segments.Length == 6)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (request.RequestUri.Host == "api.steampowered.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Metadata) });
            if (request.RequestUri.Host == "steamcommunity.com" && CommunityPage != null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CommunityPage) });

            var content = new ByteArrayContent(Image);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class SteamSearchResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var hasMatch = request.RequestUri.Query.EndsWith("&term=Elden", StringComparison.Ordinal);
            var json = hasMatch
                ? """{"items":[{"id":100,"name":"Elden Gunfire"},{"id":1245620,"name":"ELDEN RING"}]}"""
                : """{"items":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    private static void VerifySteamArtworkRefresh(string root)
    {
        var artwork = Path.Combine(root, "steam-artwork");
        var portrait = Path.Combine(Directory.CreateDirectory(Path.Combine(artwork, "portraits")).FullName, "620.jpg");
        var original = "readable portrait fixture"u8.ToArray();
        File.WriteAllBytes(portrait, original);
        var response = new SteamImageResponse();
        using var client = new HttpClient(response);
        var replacement = "readable replacement fixture"u8.ToArray();
        using var canceled = new CancellationTokenSource();
        var cancelValidation = false;
        var steam = new SteamCatalog(artwork, staged =>
        {
            var bytes = File.ReadAllBytes(staged);
            if (cancelValidation) canceled.Cancel();
            return bytes.SequenceEqual(replacement);
        }, client);

        var published = new List<string>();
        steam.ArtworkPublished += published.Add;
        var rejected = steam.GetPortrait(620, CancellationToken.None, refresh: true).GetAwaiter().GetResult();
        Check(rejected == null && File.ReadAllBytes(portrait).SequenceEqual(original),
            "An undecodable Steam image does not replace an existing portrait");

        response.Image = replacement;
        cancelValidation = true;
        try
        {
            steam.GetPortrait(620, canceled.Token, refresh: true).GetAwaiter().GetResult();
            throw new InvalidOperationException("Steam published an image after cancellation.");
        }
        catch (OperationCanceledException)
        {
            Check(File.ReadAllBytes(portrait).SequenceEqual(original),
                "An artwork refresh canceled during validation preserves the cache");
        }

        cancelValidation = false;
        var refreshed = steam.GetPortrait(620, CancellationToken.None, refresh: true).GetAwaiter().GetResult();
        Check(refreshed == portrait && published.SequenceEqual(new[] { portrait }) && File.ReadAllBytes(portrait).SequenceEqual(replacement) &&
            !Directory.EnumerateFiles(artwork, "*.tmp", SearchOption.AllDirectories).Any(),
            "A readable Steam image replaces the existing portrait and removes staged files");

        response.Requests.Clear();
        var shelf = steam.GetShelfBackdrop(620, CancellationToken.None).GetAwaiter().GetResult();
        Check(shelf == steam.CachedShelfBackdrop(620) && File.Exists(shelf) &&
            response.Requests.Single().AbsolutePath.EndsWith("/library_hero.jpg", StringComparison.Ordinal) &&
            !Directory.Exists(Path.Combine(artwork, "backdrops")),
            "The shelf requests standard landscape artwork into a separate cache");
    }

    private static void VerifyVersionedLogo(string root)
    {
        const string hash = "8125f9e210b35d18fce9d71d5262b6a7c0e8ed81";
        var response = new SteamImageResponse
        {
            Image = [137, 80, 78, 71, 13, 10, 26, 10, 1],
            AppInfo = """
                {"data":{"5037510":{"common":{"library_assets_full":{"library_logo":{
                    "image":{"english":"HASH/logo.png"},"image2x":{"english":"HASH/logo_2x.png"}
                }}}}}}
                """.Replace("HASH", hash)
        };
        using var http = new HttpClient(response);
        var steam = new SteamCatalog(Path.Combine(root, "steam-logos"), file => File.ReadAllBytes(file).SequenceEqual(response.Image), http);
        var logo = steam.GetLogo(5037510, CancellationToken.None).GetAwaiter().GetResult();
        Check(logo != null && File.Exists(logo) && response.Requests.Count == 4 &&
            response.Requests[2].AbsoluteUri == "https://api.steamcmd.net/v1/info/5037510" &&
            response.Requests[3].AbsoluteUri == $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/5037510/{hash}/logo_2x.png",
            "Playrooms resolves its versioned Steam logo on first load when both flat aliases fail");
        Check(!SteamCatalog.VersionedLogoUrls(123, response.AppInfo).Any() &&
            !SteamCatalog.VersionedLogoUrls(5037510, response.AppInfo.Replace(hash, "https://example.test")).Any() &&
            SteamCatalog.VersionedLogoUrls(5037510, response.AppInfo).Last().EndsWith("/logo.png"),
            "Versioned logos reject unrelated app IDs and external URLs and retain a standard resolution fallback");
        response.Requests.Clear();
        Check(steam.GetLogo(5037510, CancellationToken.None).GetAwaiter().GetResult() == logo && response.Requests.Count == 0,
            "Cached versioned logos skip further requests");
    }

    private static void VerifySteamIconDownload(string root)
    {
        const int cyberpunk = 1091500;
        const string cdnIcon = "https://shared.fastly.steamstatic.com/community_assets/images/apps/1091500/6897c3848f3e0350d512f59d5bae174a1e3739f9.jpg";
        var iconBytes = "readable sidebar icon fixture"u8.ToArray();
        var response = new SteamImageResponse
        {
            Image = iconBytes,
            Metadata = """
                {"response":{"store_items":[
                  {"appid":1144200,"assets":{"community_icon":"2ff04d6677a45dd95f0add718d646185539a82d8"}},
                  {"appid":1091500,"assets":{"community_icon":"6897c3848f3e0350d512f59d5bae174a1e3739f9"}}
                ]}}
                """,
            CommunityPage = "<title>Cyberpunk 2077 :: Steam Community</title><p>View Community Hub</p>"
        };
        using var client = new HttpClient(response);
        var artwork = Path.Combine(root, "steam-icons");
        var steam = new SteamCatalog(artwork, staged => File.ReadAllBytes(staged).SequenceEqual(iconBytes), client);
        var icon = steam.GetIcon(cyberpunk, CancellationToken.None).GetAwaiter().GetResult();
        Check(icon == Path.Combine(artwork, "icons", "1091500.jpg") && File.ReadAllBytes(icon).SequenceEqual(iconBytes) &&
            response.Requests.Single(request => request.Host.EndsWith(".steamstatic.com", StringComparison.Ordinal)).AbsoluteUri == cdnIcon,
            "A matched game gets Valve's square icon from store metadata when discussions are gated");

        response.Requests.Clear();
        Check(steam.GetIcon(cyberpunk, CancellationToken.None).GetAwaiter().GetResult() == icon && response.Requests.Count == 0,
            "A saved Steam sidebar icon is reused without a network request");

        response.Metadata = response.Metadata.Replace("6897c3848f3e0350d512f59d5bae174a1e3739f9", "https://example.test/not-an-icon.jpg");
        response.CommunityPage = "<div class='apphub_AppIcon'><img src='" + cdnIcon + "'></div>";
        Check(steam.GetIcon(cyberpunk, CancellationToken.None, refresh: true).GetAwaiter().GetResult() == icon &&
            response.Requests.Single(request => request.Host != "api.steampowered.com" && request.Host != "steamcommunity.com").AbsoluteUri == cdnIcon,
            "Steam icon refresh ignores an invalid metadata hash and can still use the game's Community icon");
    }

    private static void VerifyGamePlaytime()
    {
        Check(Game.TryParsePlaytime(" 1 ", "30", out var seconds) && seconds == 5400 &&
            Game.TryParsePlaytime("0", "0", out var zero) && zero == 0, "Playtime combines whole hours and minutes");
        Check(!Game.TryParsePlaytime("-1", "30", out _) && !Game.TryParsePlaytime("1", "60", out _) &&
            !Game.TryParsePlaytime("1.5", "0", out _) && !Game.TryParsePlaytime("", "1", out _) &&
            !Game.TryParsePlaytime("2562047788015215", "31", out _), "Invalid and overflowing playtime inputs are rejected");
        Check(Game.TryParsePlaytime("2562047788015215", "30", out var upper) && upper == Int64.MaxValue / 60 * 60,
            "The largest whole-minute playtime is supported");
        var launched = new DateTime(2026, 2, 28, 12, 0, 0, DateTimeKind.Utc);
        var game = new Game { PlaySeconds = seconds, LastPlayedUtc = launched };
        game.RecordPlaytime(17);
        Check(game.PlaySeconds == 5417 && game.LastPlayedUtc == launched, "A tracked session adds to the corrected total");
        game.PlaySeconds = upper;
        game.RecordPlaytime(60);
        Check(game.PlaySeconds == Int64.MaxValue, "A long-running total does not overflow");
        Check(game.RecentPlaySeconds(launched) == null, "Legacy lifetime totals do not fabricate recent playtime");
        Check(game.RecentPlaySeconds(launched, 75) == 75 && game.RecentPlaySeconds(launched) == null,
            "A running session supplies recent playtime without writing a saved interval");
        var tracked = new Game { PlaySeconds = 10000 };
        tracked.RecordTrackedPlaytime(120, launched.AddDays(-14).AddSeconds(30));
        tracked.RecordTrackedPlaytime(90, launched.AddSeconds(-30));
        tracked.RecordTrackedPlaytime(90, launched);
        Check(tracked.PlaySeconds == 10300 && tracked.RecentPlaySeconds(launched) == 150,
            "Recent playtime clips the rolling cutoff and counts overlapping intervals once");
        Check(tracked.RecentPlaySeconds(launched, 180) == 210,
            "Recent playtime also merges an overlapping running session");
        Check(tracked.RecentPlaySeconds(launched.AddDays(15)) == 0, "Recent playtime expires automatically");
    }

    private static void VerifyRecentlyPlayed(string root)
    {
        var store = new LibraryStore(Path.Combine(root, "recent-games"));
        var now = new DateTime(2026, 5, 31, 12, 0, 0, DateTimeKind.Utc);
        var cutoff = new DateTime(2026, 2, 28, 12, 0, 0, DateTimeKind.Utc);
        var library = new Library
        {
            Games =
            [
                new Game { Title = "Boundary", LastPlayedUtc = cutoff },
                new Game { Title = "Earlier", LastPlayedUtc = cutoff.AddTicks(-1) },
                new Game { Title = "B", LastPlayedUtc = now.AddDays(-5) },
                new Game { Title = "Unplayed" },
                new Game { Title = "Newest", LastPlayedUtc = now },
                new Game { Title = "A", LastPlayedUtc = now.AddDays(-5) }
            ]
        };
        library.Games[0].RecordTrackedPlaytime(60, now);
        store.Save(library);
        library = store.Load();
        Check(library.Games.Single(game => game.Title == "Boundary").RecentPlaySeconds(now) == 60,
            "Recent tracked intervals round-trip through the saved library");
        Check(library.Preferences.RecentlyPlayedWindow == (14, 0) && library.RecentlyPlayed(now).Count() == 3,
            "Home defaults to two weeks without a saved window");
        library.Preferences.RecentlyPlayedMonths = 3;
        Check(library.Preferences.RecentlyPlayedWindow == (0, 3) &&
            library.RecentlyPlayed(now).Select(game => game.Title).SequenceEqual(["Newest", "A", "B", "Boundary"]),
            "Three calendar months includes the exact cutoff");
        library.Preferences.RecentlyPlayedMonths = 12;
        store.Save(library);
        library = store.Load();
        Check(library.Preferences.RecentlyPlayedWindow == (0, 12) && library.RecentlyPlayed(now).Count() == 5,
            "The saved Recently played window expands the results");
        library.Preferences.RecentlyPlayedMonths = 1;
        Check(library.RecentlyPlayed(now).Count() == 3, "A one-month window removes older matches");
        library.Preferences.RecentlyPlayedMonths = 0;
        Check(library.Preferences.RecentlyPlayedWindow == (14, 0), "Invalid saved Recently played windows use the default");
        library.Preferences.RecentlyPlayedMonths = 5;
        Check(library.Preferences.RecentlyPlayedWindow == (0, 6), "An old five-month window selects six months");
        foreach (var days in new[] { 7, 14 })
        {
            library.Preferences.RecentlyPlayedWindow = (days, 0);
            store.Save(library);
            library = store.Load();
            library.Games[0].LastPlayedUtc = now.AddDays(-days);
            library.Games[1].LastPlayedUtc = now.AddDays(-days).AddTicks(-1);
            Check(library.Preferences.RecentlyPlayedWindow == (days, 0) && library.RecentlyPlayed(now).Count() == 4,
                $"The {days}-day preset persists and includes its exact boundary");
        }
    }

    public static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--write-priority")
        {
            var resultFile = args[1];
            File.WriteAllText(resultFile + ".pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!SpinWait.SpinUntil(() => File.Exists(resultFile + ".ready"), TimeSpan.FromSeconds(8))) return;
            using (var process = Process.GetCurrentProcess())
                File.WriteAllText(resultFile, process.PriorityClass.ToString());
            return;
        }

        var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            QbittorrentConnectionTests.Run(Check).GetAwaiter().GetResult();
            VerifySteamGridDb().GetAwaiter().GetResult();
            VerifyRawg().GetAwaiter().GetResult();
            SocialAccountsClientTests.Run(Check).GetAwaiter().GetResult();
            CommunityClientTests.Run(Check).GetAwaiter().GetResult();
            ReviewSystemSpecsTests.Run(Check).GetAwaiter().GetResult();
            VerifyNotifications(root);
            VerifyGamePlaytime();
            VerifyArchiveProfile(root);
            VerifyRecentlyPlayed(root);
            var folder = Directory.CreateDirectory(Path.Combine(root, "Star Voyage"));
            var nested = Directory.CreateDirectory(Path.Combine(folder.FullName, "Binaries", "Win64"));
            var executable = Path.Combine(nested.FullName, "Voyage-Win64-Shipping.exe");
            File.WriteAllText(executable, "game fixture");
            File.WriteAllText(Path.Combine(folder.FullName, "unins000.exe"), "uninstaller fixture");
            File.WriteAllText(Path.Combine(root, "Aurora.exe"), "standalone fixture");

            var scan = Discovery.Scan(root, CancellationToken.None);
            Check(scan.Any(game => game.Title == "Star Voyage" && game.Path == executable), "Nested executable uses its game folder name");
            Check(scan.Count == 2 && scan.Any(game => game.Title == "Aurora"), "Standalone executable is found and uninstaller is excluded");
            var scripts = Directory.CreateDirectory(Path.Combine(root, "Script fixtures"));
            foreach (var extension in new[] { ".cmd", ".bat", ".PS1" })
            {
                var script = Path.Combine(scripts.FullName, "Play %PATH% & Game" + extension);
                var body = extension == ".PS1"
                    ? "Set-Content -LiteralPath result.txt -Value $args[0]"
                    : "@echo off\r\n>result.txt echo %~1";
                File.WriteAllText(script, body);
                Check(Discovery.Scan(scripts.FullName, CancellationToken.None).Any(game => game.Path == script),
                    "Discovery finds " + extension + " launch scripts");
                using var finished = new ManualResetEventSlim();
                using var sessions = new GameSessions();
                sessions.Ended += (_, _) => finished.Set();
                sessions.Launch(extension, script, "\"two %PATH% words\"");
                var result = Path.Combine(scripts.FullName, "result.txt");
                Check(finished.Wait(TimeSpan.FromSeconds(8)) && File.Exists(result) && File.ReadAllText(result).Trim() == "two %PATH% words",
                    extension + " runs from its own folder, receives arguments, and completes its session");
                File.Delete(result);
            }
            var matches = new[] { new SteamMatch(41, "Star Voyage 2", null), new SteamMatch(19, "STAR: VOYAGE", null) };
            Check(SteamCatalog.ExactMatch("Star Voyage", matches).Id == 19, "Only normalized exact titles auto-match");
            Check(SteamCatalog.ExactMatch("Aurora", matches) == null, "Similar titles are left unmatched");
            const string steamDetails = """{"19":{"success":true,"data":{"name":" Star Voyage "}}}""";
            Check(SteamCatalog.ParseGameDetails(19, steamDetails)?.Title == "Star Voyage" &&
                SteamCatalog.ParseGameDetails(31, steamDetails) == null, "Pending game titles come from the matched Steam App ID");
            const string steamReviews = """{"response":{"query_summary":{"num_reviews":1,"review_score_desc":"Very Positive","total_positive":81,"total_negative":19,"total_reviews":100}}}""";
            Check(SteamCatalog.ParseReviewSummary(steamReviews) is { Description: "Very Positive", Positive: 81, Total: 100 } &&
                SteamCatalog.ParseReviewSummary("""{"response":{"query_summary":{"total_positive":12,"total_reviews":10}}}""") == null &&
                SteamCatalog.ParseReviewSummary("""{"response":{"reviews":[]}}""") == null,
                "Steam review summaries use the aggregate totals and reject inconsistent or missing values");
            Check(SteamCatalog.ExactMatch("Star Voyage", new[] { matches[1], new SteamMatch(31, "Star Voyage", null) }) == null, "Ambiguous exact titles require manual confirmation");
            var json = "{\"items\":[{\"id\":620,\"name\":\"Portal 2\",\"type\":\"app\",\"tiny_image\":\"https://shared.fastly.steamstatic.com/portal.jpg\"},{\"id\":1,\"name\":\"Bundle\",\"type\":\"bundle\"}]}";
            Check(SteamCatalog.ParseSearch(json).Single().Id == 620, "Store search reads app IDs and skips bundles");
            using var searchClient = new HttpClient(new SteamSearchResponse());
            var steamSearch = new SteamCatalog(root, _ => false, searchClient);
            var similarTitles = steamSearch.Search("Elden Rign", CancellationToken.None).GetAwaiter().GetResult();
            Check(similarTitles.FirstOrDefault()?.Id == 1245620 && SteamCatalog.ExactMatch("Elden Rign", similarTitles) == null,
                "A mistyped manual Steam search suggests the closest app and does not auto-match it");
            const string steamIcon = "https://shared.fastly.steamstatic.com/community_assets/images/apps/2380050/7631e6879c528a753c764fb9af22ba7326736655.jpg";
            var iconPage = "<div class='apphub_AppIcon'><img src='" + steamIcon + "'></div>";
            Check(SteamCatalog.FindCommunityIcon(2380050, iconPage) == steamIcon, "Steam Community exposes the square icon for its app");
            Check(SteamCatalog.FindCommunityIcon(620, iconPage) == null &&
                SteamCatalog.FindCommunityIcon(2380050, iconPage.Replace("shared.fastly.steamstatic.com", "example.com")) == null,
                "Steam icon lookup rejects mismatched apps and unrelated image hosts");
            const string cdn = "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/2380050/";
            const string heroMetadata = "{\"response\":{\"store_items\":[{\"appid\":2380050,\"assets\":{\"asset_url_format\":\"steam/apps/2380050/\u0024{FILENAME}\",\"library_hero\":\"asset-hash/library_hero.jpg\",\"library_hero_2x\":\"asset-hash/library_hero_2x.jpg\"}}]}}";
            Check(SteamCatalog.LibraryHeroUrls(2380050, heroMetadata).SequenceEqual(new[] { cdn + "asset-hash/library_hero_2x.jpg", cdn + "asset-hash/library_hero.jpg" }),
                "Versioned Steam artwork URLs prefer the 2x Library Hero");
            Check(!SteamCatalog.LibraryHeroUrls(620, heroMetadata).Any(), "Library Hero metadata is matched to the selected game");
            var portraitMetadata = heroMetadata.Replace("library_hero", "library_capsule");
            Check(SteamCatalog.LibraryPortraitUrls(2380050, portraitMetadata)
                    .SequenceEqual(new[] { cdn + "asset-hash/library_capsule_2x.jpg", cdn + "asset-hash/library_capsule.jpg" }) &&
                !SteamCatalog.LibraryPortraitUrls(620, portraitMetadata).Any() &&
                !SteamCatalog.LibraryPortraitUrls(2380050, portraitMetadata.Replace("steam/apps/2380050/", "https://example.test/")).Any(),
                "Versioned portrait capsules prefer 2x and validate the game's Steam asset path");
            Check(SteamCatalog.LibraryLogoUrls(2380050).Take(2).SequenceEqual(new[] { cdn + "logo_2x.png", cdn + "logo.png" }) &&
                !SteamCatalog.LibraryLogoUrls(0).Any(), "Steam logo downloads prefer transparent Library Logo assets for the selected app");
            Check(SteamCatalog.LibraryLogoUrls(3357650).Any(url => url.EndsWith("/3357650/405574ce52d96aaad729fa0fe926db98078e8efb/logo_2x.png")),
                "PRAGMATA includes a versioned Steam logo fallback");
            var steamFolder = Path.Combine(root, "steam");
            var logoFolder = Directory.CreateDirectory(Path.Combine(steamFolder, "appcache", "librarycache", "2380050"));
            var hashedLogo = Path.Combine(logoFolder.CreateSubdirectory("950fa3491c3888408595568c1cfaf31568223c38").FullName, "logo.png");
            var flatLogo = Path.Combine(logoFolder.Parent.FullName, "2380050_logo.png");
            File.WriteAllText(hashedLogo, "versioned Steam logo fixture");
            File.WriteAllText(flatLogo, "legacy Steam logo fixture");
            Check(SteamCatalog.LocalLogoPaths(2380050, steamFolder).SequenceEqual(new[] { hashedLogo, flatLogo }) &&
                !SteamCatalog.LocalLogoPaths(620, steamFolder).Any(), "Steam logo lookup supports versioned and legacy client caches for the selected app");
            const string steamGenres = "{\"2380050\":{\"success\":true,\"data\":{\"genres\":[{\"description\":\" Action \"},{\"description\":\"action\"},{\"description\":\"Adventure\"},{\"description\":\"Racing\"},{\"description\":\"Simulation\"}]}}}";
            Check(SteamCatalog.ParseGenres(2380050, steamGenres).SequenceEqual(new[] { "Action", "Adventure", "Racing", "Simulation" }) &&
                SteamCatalog.ParseGenres(620, steamGenres) == null, "Steam genres retain all unique entries for the selected app");
            const string tagPage = "<meta content='https://store.steampowered.com/app/2380050/Star_Trucker/' property='og:url'>" +
                "<div class='glance_tags popular_tags'>" +
                "<a href='https://store.steampowered.com/tags/en/Space%20Sim/?snr=1' class='app_tag'>Space Sim</a>" +
                "<a class='app_tag' href='/tags/en/Truck%20%26%20Trailer/'>Truck &amp; Trailer</a>" +
                "<a class='app_tag' href='/tags/en/space%20sim/'>space sim</a>" +
                "<a class='app_tag' href='https://example.test/tags/en/Other/'>Other</a></div>";
            Check(SteamCatalog.ParseStoreTags(2380050, tagPage).SequenceEqual(new[] { "Space Sim", "Truck & Trailer" }) &&
                SteamCatalog.ParseStoreTags(620, tagPage) == null &&
                SteamCatalog.ParseStoreTags(2380050, "<title>Age check</title>") == null,
                "Steam store tags retain display order and reject unrelated pages and links");
            const string screenshots = "{\"2380050\":{\"success\":true,\"data\":{\"screenshots\":[{\"path_full\":\"https://example.test/bad.jpg\"},{\"path_full\":\"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/2380050/ss_example.jpg\",\"path_thumbnail\":\"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/2380050/ss_example.600x338.jpg\"}]}}}";
            Check(SteamCatalog.ScreenshotUrls(2380050, screenshots).Single() == cdn + "ss_example.jpg",
                "The screenshot fallback uses full-size game artwork from Steam");
            VerifySteamArtworkRefresh(root);
            VerifySteamIconDownload(root);
            VerifyVersionedLogo(root);
            var profileRoot = Directory.CreateDirectory(Path.Combine(root, "storage")).FullName;
            var imported = Directory.CreateDirectory(Path.Combine(profileRoot, "artwork", "custom")).FullName;
            File.WriteAllBytes(Path.Combine(imported, "sample.img"), new byte[41]);
            Directory.CreateDirectory(Path.Combine(profileRoot, "music"));
            File.WriteAllBytes(Path.Combine(profileRoot, "music", "sample.wav"), new byte[9]);
            File.WriteAllBytes(Path.Combine(profileRoot, "library.json"), new byte[20]);
            var storageWatch = Directory.CreateDirectory(Path.Combine(root, "storage-fixture-games")).FullName;
            var installed = Directory.CreateDirectory(Path.Combine(storageWatch, "Installed")).FullName;
            var gameBin = Directory.CreateDirectory(Path.Combine(installed, "Bin")).FullName;
            var installedExecutable = Path.Combine(gameBin, "game.exe");
            var otherExecutable = Path.Combine(gameBin, "other.exe");
            var looseExecutable = Path.Combine(storageWatch, "loose.exe");
            var pending = Path.Combine(storageWatch, "pending.exe");
            var archive = Path.Combine(installed, "archived.tar.zst");
            var profileArchive = Path.Combine(profileRoot, "archived.tar.xz");
            File.WriteAllBytes(installedExecutable, new byte[10]);
            File.WriteAllBytes(otherExecutable, new byte[15]);
            File.WriteAllBytes(Path.Combine(installed, "data.bin"), new byte[25]);
            File.WriteAllBytes(looseExecutable, new byte[5]);
            File.WriteAllBytes(pending, new byte[90]);
            File.WriteAllBytes(archive, new byte[40]);
            File.WriteAllBytes(profileArchive, new byte[60]);
            File.WriteAllBytes(Path.Combine(storageWatch, "untracked.tar.zst"), new byte[80]);
            ProfileStorage.GamePaths[] storageGames =
            [
                new(installedExecutable, null, true), new(otherExecutable, null, true), new(looseExecutable, null, true),
                new(pending, null, false), new(pending, archive, false), new(null, archive, false),
                new(null, profileArchive, false), new(null, Path.Combine(storageWatch, "missing.tar.zst"), false)
            ];
            var gamesDirectory = new LibraryDirectory(storageWatch, "Local games");
            var actualVolume = ProfileStorage.Measure(profileRoot, gamesDirectory, storageGames)!;
            Check(actualVolume.Launcher == 80 && actualVolume.Assets == 50 && actualVolume.Installed == 55 &&
                actualVolume.Archives == 40 && actualVolume.Other >= 0 && actualVolume.Free >= 0,
                "Storage measures only archives within the selected library");
            var usage = ProfileStorage.Measure(profileRoot, gamesDirectory, storageGames, measureVolume: _ => (1000, 300))!;
            Check(usage.Launcher == 80 && usage.Assets == 50 && usage.Installed == 55 && usage.Archives == 40 &&
                usage.Other == 475 && usage.Free == 300,
                "Volume categories count nested installations and tracked archives once while excluding pending games and unrelated folders");
            var capacityOnly = ProfileStorage.Measure(profileRoot, gamesDirectory, storageGames,
                resolveVolume: path => path == storageWatch ? Path.GetPathRoot(path)! : throw new Exception("Unexpected rescan"),
                measureVolume: _ => (1000, 200), cached: usage);
            Check(capacityOnly == (usage with { Free = 200, Other = 575 }),
                "Cached storage refreshes free space without traversing installations again");
            var nestedArchive = new LibraryDirectory(installed, IsArchive: true);
            var parent = ProfileStorage.Measure(profileRoot, gamesDirectory, storageGames, libraries: [gamesDirectory, nestedArchive])!;
            Check(parent.Installed == 55 && parent.Archives == 0 &&
                ProfileStorage.Measure(profileRoot, nestedArchive, storageGames)!.Archives == 40,
                "A nested archive library owns only the archives, leaving installed games in the parent breakdown");

            var archiveVolume = Directory.CreateDirectory(Path.Combine(root, "secondary-volume")).FullName;
            var otherArchiveVolume = Directory.CreateDirectory(Path.Combine(root, "tertiary-volume")).FullName;
            var externalArchive = Path.Combine(archiveVolume, "external.tar.zst");
            var otherExternalArchive = Path.Combine(otherArchiveVolume, "other-external.tar.zst");
            File.WriteAllBytes(externalArchive, new byte[120]);
            File.WriteAllBytes(otherExternalArchive, new byte[175]);
            File.WriteAllBytes(Path.Combine(archiveVolume, "untracked.tar.zst"), new byte[80]);
            ProfileStorage.GamePaths[] allVolumes =
            [
                ..storageGames,
                new(null, externalArchive, false), new(null, externalArchive, false),
                new(null, otherExternalArchive, false), new(null, Path.Combine(archiveVolume, "missing.tar.zst"), false)
            ];
            var simulatedVolume = Path.GetPathRoot(profileRoot)!;
            var archivesDirectory = new LibraryDirectory(archiveVolume, "Cold storage", true);
            var otherDirectory = new LibraryDirectory(otherArchiveVolume, "Backup", true);
            var firstArchive = ProfileStorage.Measure(profileRoot, archivesDirectory, allVolumes,
                resolveVolume: path => path.StartsWith(archiveVolume, StringComparison.Ordinal) ? archiveVolume : simulatedVolume,
                measureVolume: volume => volume == archiveVolume ? (1500, 500) : (1000, 300));
            var secondArchive = ProfileStorage.Measure(profileRoot, otherDirectory, allVolumes,
                measureVolume: _ => (1700, 1000));
            Check(firstArchive is { Archives: 120, Other: 880, Free: 500 } &&
                secondArchive is { Archives: 175, Other: 525, Free: 1000 },
                "Archive libraries count distinct tracked files in their own folders and use their own capacity");
            Check(ProfileStorage.Measure(profileRoot, gamesDirectory, allVolumes)!.Archives == 40 &&
                ProfileStorage.Measure(profileRoot, new LibraryDirectory(Path.Combine(root, "offline")), allVolumes) == null,
                "Other directories on the same drive and offline libraries stay separate");
            var multiStore = new LibraryStore(Path.Combine(root, "multi-profile"));
            var multi = multiStore.Load();
            multi.SetLibraries([gamesDirectory, archivesDirectory, otherDirectory]);
            multiStore.Save(multi);
            var reopened = multiStore.Load();
            Check(reopened.Libraries.SequenceEqual(multi.Libraries) && reopened.Folder == storageWatch &&
                reopened.Preferences.ArchiveDirectory == archiveVolume, "Library names, paths and legacy defaults round trip");
            reopened.SetLibraries([]);
            multiStore.Save(reopened);
            Check(multiStore.Load().Libraries.Count == 0, "Removing all libraries survives restart");

            var store = new LibraryStore(Path.Combine(root, "data"));
            var library = store.Load();
            var oldDirectory = Directory.CreateDirectory(Path.Combine(root, "old-data")).FullName;
            File.WriteAllText(Path.Combine(oldDirectory, "library.json"),
                "{\"UsageNoticeAccepted\":true,\"Preferences\":{\"UnlimitedGenres\":false},\"Games\":[{\"ArtworkPosition\":{\"X\":0.7,\"Y\":0.5}}]}");
            var oldLibrary = new LibraryStore(oldDirectory).Load();
            Check(oldLibrary.UsageNoticeAccepted && oldLibrary.Preferences.InterfaceFont == null && oldLibrary.Preferences.ShowRecentRss,
                "Existing libraries enable Home RSS by default without resetting their acknowledgment");
            Check(oldLibrary.Preferences.ShowStoreTags, "Old settings keep store tags visible by default");
            Check(oldLibrary.Preferences.TileColumns == null && library.Preferences.TileColumns == null &&
                oldLibrary.Preferences.TileMinimumWidth == null && library.Preferences.TileMinimumWidth == null,
                "Old and new profiles use the default game tile geometry");
            Check(oldLibrary.Preferences.CollectionTileColumns == null && library.Preferences.CollectionTileColumns == null &&
                oldLibrary.Preferences.CollectionTileMinimumWidth == null && library.Preferences.CollectionTileMinimumWidth == null,
                "Old and new profiles use the default collection tile geometry");
            Check(!oldLibrary.Preferences.DisableArtworkAccent && !library.Preferences.DisableArtworkAccent,
                "Existing and new profiles enable artwork accents by default");
            Check(!oldLibrary.Preferences.DisableTranslucency && !oldLibrary.Preferences.DisableContextMenuTranslucency &&
                !library.Preferences.DisableTranslucency && !library.Preferences.DisableContextMenuTranslucency,
                "Existing and new profiles enable global and context menu translucency by default");
            Check(!oldLibrary.Preferences.SetProcessPriority && !library.Preferences.SetProcessPriority,
                "Existing and new profiles leave game process priority unchanged by default");
            Check(!oldLibrary.Preferences.EnableLooseyOverlay && !library.Preferences.EnableLooseyOverlay,
                "Existing and new profiles leave Loosey Overlay disabled by default");
            Check(!oldLibrary.Preferences.PlayThemeMusic && !library.Preferences.PlayThemeMusic,
                "Existing and new profiles leave theme music off by default");
            Check(!oldLibrary.Preferences.DisableSocialActivitySharing && !library.Preferences.DisableSocialActivitySharing,
                "Existing and new profiles share activity with accepted friends by default");
            Check(!oldLibrary.Preferences.UsePreviewUpdates && !library.Preferences.UsePreviewUpdates,
                "Existing and new profiles use Stable updates by default");
            Check(oldLibrary.Preferences.DefaultAccentColour == null && library.Preferences.DefaultAccentColour == null,
                "Existing and new profiles retain the built-in accent palette");
            Check(oldLibrary.Games.Single().ArtworkPosition.Zoom == 1, "Artwork positions saved before zoom use the original framing scale");
            Check(!library.UsageNoticeAccepted, "A fresh library requires acknowledgement of the usage notice");
            var collection = new GameCollection { Name = "Weekend" };
            var launched = new DateTime(2026, 11, 19, 12, 30, 0, DateTimeKind.Utc);
            library.Folder = root;
            library.UsageNoticeAccepted = true;
            library.Collections.Add(collection);
            library.Games.Add(new Game { Title = "Star Voyage", Path = executable, SteamId = 19, PlaySeconds = 271, LastPlayedUtc = launched, CollectionIds = new List<string> { collection.Id } });
            var replacement = Guid.NewGuid().ToString("N");
            library.Games[0].CustomArtworkId = replacement;
            library.Games[0].ArtworkPosition = new ArtworkPosition { X = .72, Y = .39, Zoom = 1.65 };
            library.Games[0].Genres = SteamCatalog.ParseGenres(2380050, steamGenres);
            library.Games[0].GenreSteamId = library.Games[0].SteamId;
            library.Games[0].SteamGenresComplete = true;
            library.Games[0].SteamTags = SteamCatalog.ParseStoreTags(2380050, tagPage);
            library.Games[0].TagSteamId = library.Games[0].SteamId;
            library.Games[0].ManualTags = new List<string> { "Co-op" };
            library.Games[0].Developers = new List<string> { "Rockstar North" };
            library.Games[0].Publishers = new List<string> { "Rockstar Games" };
            library.Games[0].DetailsSteamId = 19;
            library.Games[0].ReleaseDate = new DateTime(2026, 10, 21);
            library.Games[0].Scale = GameScale.AAA;
            library.Preferences.DisablePlaytimeTracking = true;
            library.Preferences.HideTilePlaytime = true;
            library.Preferences.HideTileModIndicator = true;
            library.Preferences.TileColumns = 4;
            library.Preferences.TileMinimumWidth = 160;
            library.Preferences.CollectionTileColumns = 3;
            library.Preferences.CollectionTileMinimumWidth = 224;
            library.Preferences.FriendlyLaunchDates = true;
            library.Preferences.ShowStoreTags = false;
            library.Preferences.DisableArtworkAccent = true;
            library.Preferences.DefaultAccentColour = "#31415D";
            library.Preferences.Colourway = "Classic";
            library.Preferences.WidgetRadius = 8;
            library.Preferences.WidgetShadowStrength = 50;
            library.Preferences.DisableContextMenuTranslucency = true;
            library.Preferences.UsePreviewUpdates = true;
            library.Preferences.DisableSocialActivitySharing = true;
            library.Collections.Add(new GameCollection
            {
                Name = "Space adventures", Rules = new List<CollectionRule>
                {
                    new CollectionRule { Attribute = CollectionAttribute.Genre, Operator = CollectionOperator.Is, Qualifier = "adventure" },
                    new CollectionRule { Attribute = CollectionAttribute.SteamTag, Operator = CollectionOperator.Contains, Qualifier = "space" },
                    new CollectionRule { Attribute = CollectionAttribute.SteamTag, Operator = CollectionOperator.IsNot, Qualifier = "action" }
                }
            });
            store.Save(library);
            var saved = store.Load();
            var savedGame = saved.Games[0];
            Check(saved.Preferences.HideTilePlaytime && saved.Preferences.HideTileModIndicator && saved.Preferences.FriendlyLaunchDates,
                "Tile visibility and launch date preferences survive reload");
            Check(saved.Preferences.TileColumns == 4 && saved.Preferences.TileMinimumWidth == 160, "The game tile geometry survives reload");
            Check(saved.Preferences.CollectionTileColumns == 3 && saved.Preferences.CollectionTileMinimumWidth == 224,
                "Collection tile geometry survives reload independently of game tiles");
            Check(savedGame.TagNames.SequenceEqual(new[] { "Co-op" }) && savedGame.SteamTagsFor().Contains("Space Sim"),
                "Manual tags override the displayed tag list while Steam tags remain available");
            var developerRule = new CollectionRule
            {
                Attribute = CollectionAttribute.Developer,
                Operator = CollectionOperator.Contains,
                Qualifier = "rockstar"
            };
            Check(developerRule.Matches(savedGame) &&
                new CollectionRule { Attribute = CollectionAttribute.Publisher, Qualifier = "Rockstar Games" }.Matches(savedGame),
                "Developer and publisher rules match persisted Steam details");
            Check(savedGame.ReleaseDate?.Year == 2026 && savedGame.Scale == GameScale.AAA && saved.Preferences.DisablePlaytimeTracking,
                "Game release date, scale and playtime preference survive reload");
            var scaleRule = new CollectionRule { Attribute = CollectionAttribute.Scale, Qualifier = "aa" };
            Check(scaleRule.Matches(new Game { Scale = GameScale.AA }) && !scaleRule.Matches(savedGame),
                "An exact Scale rule distinguishes AA from AAA without case sensitivity");
            scaleRule.Operator = CollectionOperator.Contains;
            Check(scaleRule.Matches(savedGame), "Scale supports substring matching");
            scaleRule.Operator = CollectionOperator.IsNot;
            scaleRule.Qualifier = "Unspecified";
            Check(scaleRule.Matches(savedGame) && !scaleRule.Matches(new Game()), "Scale distinguishes unclassified games");
            var yearRule = new CollectionRule { Attribute = CollectionAttribute.ReleaseYear, Qualifier = "2026" };
            Check(yearRule.Matches(savedGame) && !yearRule.Matches(new Game { ReleaseDate = savedGame.ReleaseDate }),
                "Release year uses only current details");
            yearRule.Operator = CollectionOperator.Before;
            Check(!yearRule.Matches(savedGame), "Before excludes the entered year");
            yearRule.Qualifier = "2027";
            Check(yearRule.Matches(savedGame), "Before includes previous years");
            yearRule.Operator = CollectionOperator.After;
            yearRule.Qualifier = "2025";
            Check(yearRule.Matches(savedGame) && !yearRule.Matches(new Game()), "After needs a known, later year");
            yearRule.Operator = CollectionOperator.Between;
            yearRule.EndYear = "2026";
            Check(yearRule.Matches(savedGame), "Between includes the final year");
            yearRule.Qualifier = "2026";
            Check(yearRule.Matches(savedGame), "A single-year range includes both endpoints");
            yearRule.EndYear = "202";
            Check(!yearRule.Matches(savedGame), "Incomplete ranges never match");
            savedGame.IsModded = true;
            Check(new CollectionRule { Attribute = CollectionAttribute.Modded, Qualifier = "Yes" }.Matches(savedGame),
                "Modded rules use the current managed installation status");
            Check(saved.UsageNoticeAccepted, "The first-run acknowledgement is stored between launches");
            Check(saved.Preferences.UsePreviewUpdates, "Next preview opt-in survives reload");
            Check(saved.Preferences.DisableSocialActivitySharing, "Turning off friend activity sharing survives reload");
            Check(saved.Folder == root && saved.Games[0].CollectionIds.Single() == saved.Collections[0].Id, "Watched folder and collection membership survive reload");
            Check(saved.Games[0].PlaySeconds == 271 && saved.Games[0].LastPlayedUtc == launched && saved.Games[0].SteamId == 19, "Play history and Steam ID survive reload");
            var simulation = new GameCollection { GenreFilters = new List<string> { "Simulation" } };
            var simulationRule = new CollectionRule { Attribute = CollectionAttribute.Genre, Qualifier = "Simulation" };
            Check(saved.Games[0].SteamGenresComplete && saved.Games[0].Genres.Count == 4 &&
                simulation.Includes(saved.Games[0]) && simulationRule.Matches(saved.Games[0]) &&
                simulation.Includes(new Game { Genres = saved.Games[0].Genres, ManualGenres = true }),
                "All saved genres are available to legacy filters and collection rules");
            var rules = saved.Collections.Single(item => item.IsDynamic);
            Check(!saved.Preferences.ShowStoreTags && rules.Includes(saved.Games[0]) && saved.Games[0].SteamTagsFor().Contains("Space Sim"),
                "Hidden store tags still work in mixed collection rules after reload");
            Check(saved.Preferences.DisableArtworkAccent, "The artwork accent opt-out survives reload");
            Check(saved.Preferences.DefaultAccentColour == "#31415D", "The default accent colour survives reload");
            Check(saved.Preferences.Colourway == "Classic" && saved.Preferences.WidgetRadius == 8 &&
                saved.Preferences.WidgetShadowStrength == 50, "Explicit colourway, radius and shadow preferences survive reload");
            Check(!saved.Preferences.DisableTranslucency && saved.Preferences.DisableContextMenuTranslucency,
                "The saved context menu preference is independent of global translucency");
            saved.Games[0].SteamId = 620;
            Check(!saved.Games[0].SteamTagsFor().Any() && !rules.Includes(saved.Games[0]) &&
                !rules.Rules[2].Matches(saved.Games[0]),
                "A new Steam ID hides stale tags and an unknown tag source does not satisfy exclusion");
            rules.MatchAnyGenre = true;
            Check(rules.Includes(saved.Games[0]), "Match any includes a game when one of its rules matches");
            saved.Games[0].SteamId = 19;
            Check(saved.Games[0].CustomArtworkId == replacement && saved.Games[0].ArtworkPosition.X == .72 &&
                saved.Games[0].ArtworkPosition.Y == .39 && saved.Games[0].ArtworkPosition.Zoom == 1.65,
                "Artwork replacement, position and zoom are saved per game");
            Check(store.CustomArtworkPath("../other") == null &&
                store.CustomArtworkPath(replacement) == Path.Combine(store.ArtworkDirectory, "custom", replacement + ".img"),
                "Replacement artwork is confined to the launcher-managed cache");
            Check(store.ThemeMusicPath("../" + replacement + ".mp3") == null &&
                store.ThemeMusicPath("../" + replacement + ".opus") == null &&
                store.ThemeMusicPath(replacement + ".exe") == null &&
                store.ThemeMusicPath(replacement + ".opus") == Path.Combine(root, "data", "music", replacement + ".opus") &&
                store.ThemeMusicPath(replacement + ".wav") == Path.Combine(root, "data", "music", replacement + ".wav"),
                "Imported music is confined to the profile music folder and supported extensions");
            saved.Games[0].Title = "Renamed";
            store.Save(saved);
            var libraryPath = Path.Combine(root, "data", "library.json");
            var backupPath = libraryPath + ".bak";
            var backup = File.ReadAllText(backupPath);
            File.WriteAllText(libraryPath, "broken");
            var recovered = store.Load();
            Check(recovered.Games.Single().Title == "Star Voyage", "Previous library is recovered when the latest save is unreadable");
            recovered.Games[0].Title = "Recovered and edited";
            store.Save(recovered);
            Check(File.ReadAllText(backupPath) == backup, "Saving a recovered library preserves the last readable backup");
            Check(store.Load().Games.Single().Title == "Recovered and edited", "A recovered library can save new edits");
            recovered.Games[0].Title = "Edited again";
            store.Save(recovered);
            Check(File.ReadAllText(backupPath) != backup, "Later saves resume rotating the recovery backup");
            foreach (var invalidLibrary in new[] { "{\"Games\":[null]}", "{\"Collections\":[null]}", "{\"Preferences\":{\"RssFeeds\":[null]}}" })
            {
                File.WriteAllText(libraryPath, invalidLibrary);
                Check(store.Load().Games.Single().Title == "Recovered and edited",
                    "A null game, collection, or RSS record falls back to the last readable backup");
            }

            var watched = Directory.CreateDirectory(Path.Combine(root, "watch"));
            using (var changed = new ManualResetEventSlim())
            using (var watcher = new LibraryWatcher(watched.FullName))
            {
                watcher.Changed += () => changed.Set();
                watcher.Start();
                File.WriteAllText(Path.Combine(watched.FullName, "NewGame.exe"), "new");
                Check(changed.Wait(TimeSpan.FromSeconds(8)), "New executables trigger a watcher notification");
                changed.Reset();
                File.WriteAllText(Path.Combine(watched.FullName, "NewGame.cmd"), "new");
                Check(changed.Wait(TimeSpan.FromSeconds(8)), "New launch scripts trigger a watcher notification");
            }

            using (var finished = new ManualResetEventSlim())
            using (var sessions = new GameSessions())
            {
                long seconds = -1;
                sessions.Ended += (id, elapsed) => { if (id == "session") { seconds = elapsed; finished.Set(); } };
                var command = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                sessions.Launch("session", command, "/d /c exit 0", setProcessPriority: true);
                Check(finished.Wait(TimeSpan.FromSeconds(8)) && seconds >= 0, "Exited executable completes its tracked session");
                finished.Reset();
                seconds = -1;
                sessions.Launch("session", () => Process.Start(new ProcessStartInfo(command, "/d /c exit 0")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                }), setProcessPriority: false, trackPlaytime: false);
                Check(finished.Wait(TimeSpan.FromSeconds(8)) && seconds == 0 && !sessions.IsRunning("session"),
                    "An activated app process completes its session with playtime disabled");
            }

            foreach (var setProcessPriority in new[] { false, true })
            {
                using (var finished = new ManualResetEventSlim())
                using (var sessions = new GameSessions())
                {
                    sessions.Ended += (id, elapsed) => { if (id == "priority") finished.Set(); };
                    var resultFile = Path.Combine(root, "priority-" + setProcessPriority + ".txt");
                    var arguments = "--write-priority \"" + resultFile + "\"";
                    var executablePath = Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate the fixture executable.");
                    sessions.Launch("priority", executablePath, arguments, setProcessPriority);
                    var processFile = resultFile + ".pid";
                    Check(SpinWait.SpinUntil(() => File.Exists(processFile) && new FileInfo(processFile).Length > 0, TimeSpan.FromSeconds(8)),
                        "The session fixture reported its process ID");
                    var processId = int.Parse(File.ReadAllText(processFile), System.Globalization.CultureInfo.InvariantCulture);
                    Check(sessions.RunningGameId(processId) == "priority" && sessions.RunningGameId(Environment.ProcessId) == null,
                        "Only the live tracked process maps to the running game");
                    // Let the child read its own priority after checking the running session.
                    File.WriteAllText(resultFile + ".ready", "");
                    Check(finished.Wait(TimeSpan.FromSeconds(8)) && File.Exists(resultFile), "The launch priority probe completed");
                    Check(sessions.RunningGameId(processId) == null, "The tracked process stops mapping to a game after exit");
                    Check((File.ReadAllText(resultFile) == "High") == setProcessPriority,
                        setProcessPriority ? "The opted-in executable receives High process priority" :
                            "The opted-out executable does not receive High process priority");
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static void VerifyNotifications(string root)
    {
        var path = Path.Combine(root, "notification-fixture.json");
        var history = new LauncherNotifications(path);
        var item = new LauncherNotification(LauncherNotificationKind.Transfer, "transfer-1", "Download complete", "Test archive");
        Check(history.Add([item, item]).Count == 1 && history.Items.Count == 1, "Notification history deduplicates an event");
        history = new LauncherNotifications(path);
        Check(history.Add([item]).Count == 0 && history.Items.Count == 1 && !history.Items[0].Read,
            "Notification deduplication and unread state persist across restart");
        history.MarkRead("transfer-1");
        Check(new LauncherNotifications(path).Items.Single().Read, "Reading a notification persists its read state");
        var feed = Guid.NewGuid();
        history.Add([], feed, ["baseline"]);
        Check(new LauncherNotifications(path).ObservedRss(feed)?.SequenceEqual(["baseline"]) == true,
            "The RSS notification cursor persists independently of the cached feed");
        var titles = LauncherNotifications.MatchGameTitles(
            "We can control the ship. STAR—VOYAGE and Portal 2 were updated. Portal 20 and HADES also shipped.",
            ["Control", "Star Voyage", "Portal 2", "Portal 20", "Portal 3", "Hades"]);
        Check(titles.SequenceEqual(["Star Voyage", "Portal 2", "Portal 20", "Hades"]),
            "RSS title matching handles punctuation, case, word boundaries, and multiple games");
        Check(LauncherNotifications.MatchGameTitles("Portal 2 and \uD83D", ["Portal 2"]).SequenceEqual(["Portal 2"]),
            "An incomplete surrogate in cached body text does not prevent game matching");

        var largeFeed = Guid.NewGuid();
        var articles = Enumerable.Range(0, 120_000).Select(index => "Rss:" + index.ToString("X64")).ToArray();
        history = new LauncherNotifications(path);
        history.Add([], largeFeed, articles);
        history = new LauncherNotifications(path);
        Check(history.Items.Single().Read && history.ObservedRss(feed)?.Single() == "baseline" &&
            history.ObservedRss(largeFeed)?.FirstOrDefault() == articles[0],
            "An oversized RSS baseline preserves history, read state and other feed cursors across restart");
        var first = new LauncherNotification(LauncherNotificationKind.FriendGameStarted, "first-player", "Friend started playing", "Fixture Game",
            SocialRecipient: "first-account");
        var second = first with { Key = "second-player", SocialRecipient = "second-account" };
        history.Add([first, second]);
        history = new LauncherNotifications(path);
        Check(history.Items.Where(entry => entry.IsVisibleTo("first-account")).Select(entry => entry.Key)
            .SequenceEqual(["first-player", "transfer-1"]) && history.Items.Where(entry => entry.IsVisibleTo(null)).Single().Key == "transfer-1",
            "Friend activity history stays scoped to its signed-in recipient after reload");
        history.MarkRead(socialRecipient: "first-account");
        Check(history.Items.Single(entry => entry.Key == first.Key).Read && !history.Items.Single(entry => entry.Key == second.Key).Read,
            "Marking notifications as read leaves another account's friend alerts unread");

        var request = new SocialFriendRequestEvent(Guid.NewGuid(), "incoming", "Fixture sender");
        var received = LauncherNotifications.FriendRequest("first-account", request);
        var accepted = LauncherNotifications.FriendRequest("first-account", request with { Kind = "accepted" });
        var other = LauncherNotifications.FriendRequest("second-account", request);
        Check(history.Add([received, received, accepted, other]).Count == 3,
            "Friend request notification keys distinguish event kind and recipient and deduplicate repeated delivery");
        history = new LauncherNotifications(path);
        Check(history.Add([received, accepted, other]).Count == 0 &&
            history.Items.Where(entry => entry.IsVisibleTo(null)).Single().Key == "transfer-1" &&
            history.Items.Where(entry => entry.IsVisibleTo("first-account") && entry.IsSocial).Count() == 3,
            "Friend request deduplication and visibility survive restart");
        history.MarkRead(other.Key, socialRecipient: "first-account");
        history.MarkRead(socialRecipient: "first-account");
        Check(history.Items.Single(entry => entry.Key == received.Key).Read &&
            history.Items.Single(entry => entry.Key == accepted.Key).Read &&
            !history.Items.Single(entry => entry.Key == other.Key).Read,
            "Individual and bulk read actions keep the signed-in account's friend notifications separate");
    }
}
