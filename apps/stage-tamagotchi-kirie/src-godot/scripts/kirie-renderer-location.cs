/// <summary>
/// Where the host loads renderer pages from, and how hash routes attach to them.
///
/// Port of Electron's <c>src/main/libs/electron/location.ts</c>
/// (<c>getRendererRoot</c>, <c>getPreloadPath</c>, <c>baseUrl</c>,
/// <c>withHashRoute</c>). Windows call these when they load a page, not when
/// their manager is set up, so each new window loads from the current root;
/// in development the base URL ignores the packaged path and uses the dev
/// server URL instead.
///
/// Kirie adaptations, all documented on the member:
/// <list type="bullet">
/// <item>There is no preload script: CEF pages talk to the host over Eventa,
/// so <c>getPreloadPath</c> has no equivalent (deliberately unported).</item>
/// <item>The packaged renderer is a <c>res://</c> page (see
/// <c>Main.ResolveInitialUrl</c>), not a file on disk; the file target below
/// is kept for parity with <c>withHashRoute</c>'s file branch.</item>
/// <item>Navigation-error swallowing from <c>load</c> (the Electron
/// <c>ERR_ABORTED</c> hash-route false alarm) has no CEF equivalent yet; the
/// host loads URLs directly. Deliberately unported.</item>
/// </list>
/// </summary>
internal sealed record KirieUrlTarget(string Url);

/// <summary>Parity with <c>withHashRoute</c>'s file branch: a file plus the load options.</summary>
internal sealed record KirieFileTarget(
    string FilePath,
    string? Hash,
    IReadOnlyDictionary<string, string>? Query);

internal static class KirieRendererLocation
{
    /// <summary>
    /// Directory holding the packaged renderer <c>index.html</c>, resolved
    /// from the main bundle directory. Mirrors <c>getRendererRoot</c>.
    /// </summary>
    public static string ResolveRendererRoot(string mainDirname)
    {
        return Path.GetFullPath(Path.Combine(mainDirname, "..", "renderer"));
    }

    /// <summary>
    /// Packaged page file under the renderer root. Mirrors the file branch of <c>baseUrl</c>.
    /// </summary>
    public static string PackagedPageFile(string rendererRoot, string filename = "index.html")
    {
        return Path.Combine(rendererRoot, filename ?? "index.html");
    }

    /// <summary>
    /// Development page URL: replaces the last segment of the dev server URL
    /// path with <c>filename</c>, mirroring the URL branch of
    /// <c>baseUrl</c> (which ignores the packaged root and reuses
    /// <c>ELECTRON_RENDERER_URL</c>). Query and fragment survive.
    /// </summary>
    public static string DevPageUrl(string devServerUrl, string filename = "index.html")
    {
        var builder = new UriBuilder(devServerUrl);
        var segments = builder.Path.Split('/');
        var kept = segments.Length == 0 ? Array.Empty<string>() : segments[..^1];
        builder.Path = string.Join('/', kept.Concat(new[] { filename ?? "index.html" }));
        return builder.Uri.ToString();
    }

    /// <summary>
    /// Adds a hash route and optional query to a URL base, mirroring
    /// <c>withHashRoute</c>'s URL branch: the trailing <c>/</c> is trimmed,
    /// query pairs are appended, and the route hangs under <c>#</c>.
    /// </summary>
    public static KirieUrlTarget WithHashRoute(
        string baseUrl,
        string hashRoute,
        IReadOnlyDictionary<string, string>? query = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentNullException.ThrowIfNull(hashRoute);

        // The base carries no fragment: the route replaces it, like the URL
        // branch of withHashRoute (which sets .hash on the parsed URL).
        var trimmed = baseUrl.EndsWith('/') ? baseUrl[..^1] : baseUrl;
        var schemeEnd = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0 && trimmed.IndexOf('/', schemeEnd + 3) < 0)
        {
            // WHATWG URL serializes an empty path as "/": "http://host" plus
            // a query reads "http://host/?query", so keep the root slash.
            trimmed += "/";
        }

        var text = new System.Text.StringBuilder(trimmed);
        if (query is not null && query.Count > 0)
        {
            text.Append(trimmed.Contains('?') ? '&' : '?');
            text.Append(string.Join('&', query.Select(pair =>
                $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")));
        }

        text.Append('#');
        text.Append(hashRoute.StartsWith('#') ? hashRoute[1..] : hashRoute);
        return new KirieUrlTarget(text.ToString());
    }

    /// <summary>
    /// Mirrors <c>withHashRoute</c>'s file branch: the hash and query travel
    /// as load options next to the file path.
    /// </summary>
    public static KirieFileTarget WithFileHashRoute(
        string filePath,
        string hashRoute,
        IReadOnlyDictionary<string, string>? query = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(hashRoute);
        return new KirieFileTarget(filePath, hashRoute, query);
    }
}
