using System.Text.Json;

namespace LGLauncher;

internal static class UpdateFeed
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(6),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    };

    static UpdateFeed() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("LGLauncher/" + CurrentVersion);

    internal static Version CurrentVersion => typeof(UpdateFeed).Assembly.GetName().Version!;
    private const string RepositoryApi = "https://api.github.com/repos/H4RL33/lg_launcher";
    private const string ReleasesApi = RepositoryApi + "/releases";
    private static readonly Uri LatestRelease = new(ReleasesApi + "/latest");
    private static readonly Uri RecentReleases = new(ReleasesApi + "?per_page=20");
    private const string Releases = "https://github.com/H4RL33/lg_launcher/releases";
    internal const long MaximumPackageSize = 256L * 1024 * 1024;
    // Keep preview and hotfix product versions distinct in the four-part Windows version.
    private const int HotfixRevisionOffset = 32767;
    internal static string DisplayVersion(Version version) => version.Revision switch
    {
        > HotfixRevisionOffset => $"{version.ToString(3)}-hotfix.{version.Revision - HotfixRevisionOffset}",
        > 0 => $"{version.ToString(3)}-next.{version.Revision}",
        _ => version.ToString(3)
    };
    internal static string ReleaseTag(Version version) => $"v{DisplayVersion(version)}";
    internal static Uri ReleasePage(Version version) => new($"{Releases}/tag/{ReleaseTag(version)}");

    internal sealed record Result(string Message, Uri? ReleasePage = null, bool UpdateAvailable = false, Package? Installer = null,
        ReleaseNotes? AvailableRelease = null, Package? SetupInstaller = null);
    internal sealed record Package(Uri Url, string Sha256, long Length, Version Version);
    internal sealed record ReleaseNotes(Version Version, string? Markdown);

    internal static async Task<Result> Check(CancellationToken token, HttpClient? client = null, ReleaseChannel channel = ReleaseChannel.Stable)
    {
        try
        {
            client ??= Client;
            if (channel == ReleaseChannel.Hotfix) return await CheckHotfix(client, token).ConfigureAwait(false);

            var address = channel == ReleaseChannel.Next ? RecentReleases : LatestRelease;
            var json = await client.GetStringAsync(address, token).ConfigureAwait(false);
            return Read(json, CurrentVersion, channel);
        }
        catch (Exception error) when (FeedUnavailable(error, token))
        {
            return new("Could not check for updates.");
        }
    }

    private static async Task<Result> CheckHotfix(HttpClient client, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Client.Timeout);
        var requestToken = deadline.Token;
        var current = CurrentVersion;
        Version? stableVersion = null;
        Result? stable = null;
        try
        {
            var json = await client.GetStringAsync(LatestRelease, requestToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            stableVersion = ReadVersion(document.RootElement, ReleaseChannel.Stable);
            if (stableVersion != null) stable = Read(document.RootElement, current, ReleaseChannel.Stable);
        }
        catch (Exception error) when (FeedUnavailable(error, token)) { }

        var currentBase = new Version(current.Major, current.Minor, current.Build);
        if (stable != null && stableVersion < currentBase) return stable;
        var baseVersion = stableVersion?.ToString(3) ?? currentBase.ToString();
        try
        {
            // A Hotfix can outlive pages of newer previews. Find revisions of the latest Stable base by tag.
            var references = await client.GetStringAsync(
                $"{RepositoryApi}/git/matching-refs/tags/v{baseVersion}-hotfix", requestToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(references);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("The hotfix references response must be an array.");
            const string tagPrefix = "refs/tags/";
            var versions = document.RootElement.EnumerateArray()
                .Select(reference => Text(reference, "ref") is { } name && name.StartsWith(tagPrefix, StringComparison.Ordinal)
                    ? ReadRevisedVersion(name[tagPrefix.Length..], ReleaseChannel.Hotfix) : null)
                .OfType<Version>()
                .Where(version => version.ToString(3) == baseVersion && Compare(version, current) > 0)
                .OrderDescending();
            foreach (var version in versions)
            {
                var tag = ReleaseTag(version);
                try
                {
                    var json = await client.GetStringAsync($"{ReleasesApi}/tags/{tag}", requestToken).ConfigureAwait(false);
                    using var release = JsonDocument.Parse(json);
                    if (ReadVersion(release.RootElement, ReleaseChannel.Hotfix) == version)
                        return Read(release.RootElement, current, ReleaseChannel.Hotfix);
                }
                catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // The release workflow may still be verifying the tagged source.
                }
            }
            return stable ?? new("Could not check for Stable updates.");
        }
        catch (Exception error) when (FeedUnavailable(error, token))
        {
            return stable is { UpdateAvailable: true } ? stable : new("Could not check for Hotfix updates.");
        }
    }

    private static bool FeedUnavailable(Exception error, CancellationToken token) =>
        error is HttpRequestException or JsonException || error is OperationCanceledException && !token.IsCancellationRequested;

    internal static async Task<string?> GetReleaseNotes(CancellationToken token, HttpClient? client = null)
    {
        var tag = ReleaseTag(CurrentVersion);
        try
        {
            var json = await (client ?? Client).GetStringAsync($"{ReleasesApi}/tags/{tag}", token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var release = document.RootElement;
            if (Text(release, "tag_name") != tag || Flag(release, "draft") ||
                Flag(release, "prerelease") != (CurrentVersion.Revision > 0)) return null;
            return ReleaseBody(release);
        }
        catch (Exception error) when (FeedUnavailable(error, token))
        {
            return null;
        }
    }

    internal static Result Read(string json, Version current, ReleaseChannel channel = ReleaseChannel.Stable)
    {
        using var document = JsonDocument.Parse(json);
        return Read(document.RootElement, current, channel);
    }

    private static Result Read(JsonElement release, Version current, ReleaseChannel channel)
    {
        if (channel == ReleaseChannel.Next && release.ValueKind != JsonValueKind.Array)
            return new("GitHub did not provide a valid Next update feed.");

        var latest = ReadVersion(release, channel);
        if (release.ValueKind == JsonValueKind.Array && channel != ReleaseChannel.Stable)
        {
            foreach (var candidate in release.EnumerateArray())
            {
                var version = ReadVersion(candidate, channel);
                if (version == null || latest != null && Compare(version, latest) <= 0) continue;
                latest = version;
                release = candidate;
            }
        }
        if (latest == null) return new(channel == ReleaseChannel.Stable
            ? "GitHub did not provide a valid stable release."
            : "No updates are currently listed for this channel.");
        if (Compare(latest, current) <= 0)
            return new(channel switch
            {
                ReleaseChannel.Stable when current.Revision is > 0 and <= HotfixRevisionOffset =>
                    "You’re on a Next preview. This copy will update when a newer Stable release is available.",
                ReleaseChannel.Stable when current.Revision > HotfixRevisionOffset =>
                    "You’re on a Hotfix build. This copy will update when a newer Stable release is available.",
                _ => "Loosey Launcher is up to date."
            });
        var (portable, setup) = ReadPackages(release, ReleaseTag(latest), latest);
        return new($"Loosey Launcher {DisplayVersion(latest)} is available.", ReleasePage(latest),
            true, portable, new(latest, ReleaseBody(release)), setup);
    }

    private static Version? ReadVersion(JsonElement release, ReleaseChannel channel)
    {
        var tag = Text(release, "tag_name");
        if (Flag(release, "draft") || tag == null || !tag.StartsWith('v') ||
            tag is "v1.1.1" or "v1.1.2" or "v1.2.0" or "v1.2.1" or "v1.2.2") return null;

        if (!Flag(release, "prerelease"))
            return Version.TryParse(tag[1..], out var stable) && stable.Build >= 0 && stable.Revision == -1 &&
                tag == ReleaseTag(stable) ? stable : null;

        return ReadRevisedVersion(tag, channel);
    }

    private static Version? ReadRevisedVersion(string tag, ReleaseChannel channel)
    {
        var suffix = channel switch
        {
            ReleaseChannel.Next => "-next.",
            ReleaseChannel.Hotfix => "-hotfix.",
            _ => null
        };
        if (suffix == null || !tag.StartsWith('v') || !tag.Contains(suffix, StringComparison.Ordinal) ||
            !Version.TryParse(tag[1..].Replace(suffix, ".", StringComparison.Ordinal), out var version) ||
            version.Revision is <= 0 or > HotfixRevisionOffset) return null;

        if (channel == ReleaseChannel.Hotfix)
            version = new(version.Major, version.Minor, version.Build, version.Revision + HotfixRevisionOffset);
        return tag == ReleaseTag(version) ? version : null;
    }

    internal static int Compare(Version left, Version right)
    {
        var threePart = new Version(left.Major, left.Minor, Math.Max(0, left.Build))
            .CompareTo(new(right.Major, right.Minor, Math.Max(0, right.Build)));
        if (threePart != 0) return threePart;

        // Stable sits between previews and emergency fixes for the same base version.
        return RevisionOrder(left).CompareTo(RevisionOrder(right));
    }

    private static long RevisionOrder(Version version) => version.Revision switch
    {
        <= 0 => HotfixRevisionOffset + 1,
        > HotfixRevisionOffset => (long)version.Revision + 1,
        _ => version.Revision
    };

    private static string? ReleaseBody(JsonElement release)
    {
        var body = Text(release, "body");
        return body is { Length: <= 64 * 1024 } && !String.IsNullOrWhiteSpace(body) ? body : null;
    }

    internal static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    private static (Package? Portable, Package? Setup) ReadPackages(JsonElement release, string tag, Version version)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return default;
        Package? portable = null;
        Package? setup = null;
        Package? legacyPortable = null;
        Package? legacySetup = null;
        const string portableName = "Loosey-Launcher.exe";
        var setupName = $"Loosey-Launcher-Setup-{version}.exe";
        var legacySetupName = $"LG-Launcher-Setup-{version}.exe";
        foreach (var asset in assets.EnumerateArray())
        {
            var name = Text(asset, "name");
            if (name == portableName) portable ??= ReadPackage(asset, tag, portableName, version);
            else if (name == setupName) setup ??= ReadPackage(asset, tag, setupName, version);
            else if (name is "LG-Launcher.exe" or "LG.Launcher.exe") legacyPortable ??= ReadPackage(asset, tag, name, version);
            else if (name == legacySetupName) legacySetup ??= ReadPackage(asset, tag, legacySetupName, version);
        }
        return (portable ?? legacyPortable, setup ?? legacySetup);
    }

    private static Package? ReadPackage(JsonElement asset, string tag, string name, Version version)
    {
        if (Text(asset, "state") != "uploaded") return null;
        var digest = Text(asset, "digest");
        if (digest == null || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !VerifiedDownload.IsSha256(digest[7..])) return null;
        var releaseUrl = new Uri($"{Releases}/download/{tag}/{name}");
        if (Text(asset, "browser_download_url") != releaseUrl.AbsoluteUri ||
            !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
            !size.TryGetInt64(out var length) || length <= 0 || length > MaximumPackageSize) return null;
        return new Package(releaseUrl, digest[7..], length, version);
    }

    private static bool Flag(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
