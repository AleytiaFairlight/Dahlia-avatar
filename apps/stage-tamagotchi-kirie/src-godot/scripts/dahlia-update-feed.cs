using System.Text.Json;

/// <summary>
/// Dahlia: a release on Dahlia's server, in the shape of GitHub's releases API. Mirrors
/// apps/stage-tamagotchi/src/main/dahlia-release-server.ts; the desktop host reads the same
/// servers through branding edits in auto-updater.ts.
/// </summary>
internal sealed record DahliaServerAsset(string? Name, string? BrowserDownloadUrl);

/// <summary>Dahlia: one release entry from Dahlia's server or GitHub's releases API.</summary>
internal sealed record DahliaServerRelease(
    string? TagName,
    bool Draft,
    bool Prerelease,
    IReadOnlyList<DahliaServerAsset> Assets);

/// <summary>
/// Dahlia: the update feed for a release. Dahlia's server keeps a copy of the newest release's
/// files and sends it faster than GitHub; the updater asks the server first and GitHub when the
/// server doesn't answer. The Kirie manifest in each release is kirie-latest-x64.json (see
/// docs/packaging-updates.md); the desktop host instead reads latest-x64.yml.
/// </summary>
internal static class DahliaUpdateFeed
{
    /// <summary>The release list on Dahlia's server, in the shape of GitHub's.</summary>
    public const string ServerReleasesUrl = "https://dahlia.aleytia.moe/api/v1/dahlia/releases";

    public const string GitHubReleasesApiUrl =
        "https://api.github.com/repos/AleytiaFairlight/Dahlia-avatar/releases";

    public const string GitHubReleasesAtomUrl =
        "https://github.com/AleytiaFairlight/Dahlia-avatar/releases.atom";

    public const string GitHubReleaseDownloadBaseUrl =
        "https://github.com/AleytiaFairlight/Dahlia-avatar/releases/download";

    /// <summary>The Kirie update manifest carried by every release.</summary>
    public const string KirieUpdateFile = "kirie-latest-x64.json";

    /// <summary>
    /// Reads release entries from a releases payload. Anything that is not a JSON array reads as
    /// no releases, so a stray error page never becomes a release.
    /// </summary>
    public static IReadOnlyList<DahliaServerRelease> ParseReleases(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var releases = new List<DahliaServerRelease>();
        foreach (var entry in payload.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var assets = new List<DahliaServerAsset>();
            if (entry.TryGetProperty("assets", out var assetsElement)
                && assetsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsElement.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    assets.Add(new DahliaServerAsset(
                        GetString(asset, "name"),
                        GetString(asset, "browser_download_url")));
                }
            }

            releases.Add(new DahliaServerRelease(
                GetString(entry, "tag_name"),
                GetBool(entry, "draft"),
                GetBool(entry, "prerelease"),
                assets));
        }

        return releases;
    }

    /// <summary>
    /// The newest finished release: drafts never ship, and Dahlia's line is beta, so prereleases
    /// count. Returns the full tag (with its leading v).
    /// </summary>
    public static string? SelectNewestTag(IEnumerable<DahliaServerRelease> releases)
    {
        return DahliaAppVersion.TryPickNewestTag(
            releases
                .Where(release => !release.Draft && release.TagName is not null)
                .Select(release => release.TagName!));
    }

    /// <summary>
    /// The newest finished release that carries <paramref name="assetName"/> (the updater's own
    /// manifest): a newer versioned release without it belongs to another app and must not win.
    /// Returns its full tag (with its leading v).
    /// </summary>
    public static string? SelectNewestTagWithAsset(IReadOnlyList<DahliaServerRelease> releases, string assetName)
    {
        return DahliaAppVersion.TryPickNewestTag(
            releases
                .Where(release => !release.Draft
                    && release.TagName is not null
                    && release.Assets.Any(asset => string.Equals(asset.Name, assetName, StringComparison.Ordinal)))
                .Select(release => release.TagName!));
    }

    /// <summary>
    /// The update feed for a release: the server folder that holds its update file (such as
    /// kirie-latest-x64.json) when the server has a copy of the release, or the fallback (the
    /// release on GitHub). A server asset that points anywhere but the server falls back, so a
    /// tampered list cannot send the updater elsewhere.
    /// </summary>
    public static string FeedUrlForRelease(
        IReadOnlyList<DahliaServerRelease> releases,
        string tag,
        string updateFile,
        string fallback)
    {
        var server = new Uri(ServerReleasesUrl);
        var asset = releases
            .Where(release => string.Equals(release.TagName, tag, StringComparison.Ordinal))
            .SelectMany(release => release.Assets)
            .FirstOrDefault(asset => string.Equals(asset.Name, updateFile, StringComparison.Ordinal))
            ?.BrowserDownloadUrl;
        if (asset is null)
        {
            return fallback;
        }

        // A root-relative copy resolves against the server, exactly like new URL(asset, server).
        if (!Uri.TryCreate(server, asset, out var url))
        {
            return fallback;
        }

        if (!url.IsAbsoluteUri
            || !string.Equals(url.Scheme, server.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(url.Host, server.Host, StringComparison.OrdinalIgnoreCase)
            || url.Port != server.Port)
        {
            return fallback;
        }

        var absolute = url.AbsoluteUri;
        return absolute[..absolute.LastIndexOf('/')];
    }

    /// <summary>
    /// Reads release tags from the GitHub releases Atom feed without an XML dependency,
    /// mirroring the desktop host's extractReleaseTagsFromAtom: only links under
    /// /AleytiaFairlight/Dahlia-avatar/releases/tag/ count, so unrelated entries never
    /// become releases. A tag with bad percent-encoding is skipped, never fatal.
    /// </summary>
    public static IReadOnlyList<string> ExtractReleaseTagsFromAtom(string atom)
    {
        const string marker = "/AleytiaFairlight/Dahlia-avatar/releases/tag/";
        var tags = new List<string>();
        var offset = 0;
        while (offset < atom.Length)
        {
            var markerIndex = atom.IndexOf(marker, offset, StringComparison.Ordinal);
            if (markerIndex < 0)
            {
                break;
            }

            var start = markerIndex + marker.Length;
            var end = start;
            while (end < atom.Length)
            {
                var ch = atom[end];
                if (ch == '"' || ch == '<' || ch == '?' || ch == '&')
                {
                    break;
                }

                end += 1;
            }

            var rawTag = atom[start..end].Trim();
            if (rawTag.Length > 0)
            {
                try
                {
                    // Atom encodes URLs, so decode in case future tags contain escaped
                    // characters. Feed entries repeat across updates: keep unique order.
                    var decodedTag = Uri.UnescapeDataString(rawTag);
                    if (decodedTag.Length > 0 && !tags.Contains(decodedTag))
                    {
                        tags.Add(decodedTag);
                    }
                }
                catch (UriFormatException)
                {
                    // Bad percent-encoding: skip the tag, keep the rest of the feed.
                }
            }

            offset = end + 1;
        }

        return tags;
    }

    private static string? GetString(JsonElement entry, string name)
    {
        if (entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static bool GetBool(JsonElement entry, string name)
    {
        if (entry.TryGetProperty(name, out var value)
            && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False))
        {
            return value.GetBoolean();
        }

        return false;
    }
}
