using System.Text.RegularExpressions;
using Eventa;

/// <summary>
/// Sherpaw asset parity for the Kirie host: the bundled model protocol and
/// the downloadable model catalog. A port of Electron's
/// <c>src/main/services/electron/bundled-sherpaw-assets.ts</c> and
/// <c>sherpaw-model-assets.ts</c>.
///
/// Triggering workflows (Electron):
/// - Sherpaw asset URL in the renderer -> <c>airi-sherpaw://assets/...</c>
///   -> <c>protocol.handle</c> -> <c>net.fetch</c> from the renderer assets
///   directory.
/// - Sherpaw <c>fetchSherpawModel</c> -> <c>airi-model://assets/...</c>
///   -> <c>ModelAssetRepository.open</c>; settings cancel through the
///   <c>electronModelAsset*</c> channels.
///
/// Differences from Electron:
/// - Kirie serves no custom protocol to CEF yet; this file owns the URL
///   validation and file resolution both protocols share, plus the remote
///   catalog shape, so a future protocol bridge plugs in unchanged. Until it
///   lands, bundled assets resolve against the renderer directory on disk and
///   remote models download through <see cref="KirieModelAssetStorage"/>.
/// - The wake word and voiceprint packs are not listed: every desktop build
///   bundles them, as in Electron.
/// </summary>
internal sealed record KirieModelAssetFile(string Name, string Url);

internal sealed record KirieModelAssetEntry(
    string Id,
    string Revision,
    string Source,
    KirieModelAssetFile[] Files);

internal static class KirieSherpawAssetEvents
{
    public static readonly InvokeEventDefinition<KirieModelAssetStatusPayload[], EmptyPayload> List =
        new("eventa:invoke:electron:model-assets:list");

    public static readonly InvokeEventDefinition<EmptyPayload, string> Ensure =
        new("eventa:invoke:electron:model-assets:ensure");

    public static readonly InvokeEventDefinition<EmptyPayload, string> Cancel =
        new("eventa:invoke:electron:model-assets:cancel");

    public static readonly InvokeEventDefinition<EmptyPayload, string> Remove =
        new("eventa:invoke:electron:model-assets:remove");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> Clear =
        new("eventa:invoke:electron:model-assets:clear");

    public static readonly EventDefinition<KirieModelAssetStatusPayload> StatusChanged =
        new("eventa:event:electron:model-assets:status-changed");
}

internal sealed record KirieModelAssetStatusPayload(
    string Id,
    string Revision,
    string State,
    KirieModelAssetProgressPayload? Progress = null,
    KirieModelAssetFailurePayload? Error = null);

internal sealed record KirieModelAssetProgressPayload(string File, long Loaded, long? Total = null);

internal sealed record KirieModelAssetFailurePayload(
    string Reason,
    string? Host = null,
    int? Status = null,
    string Message = "");

/// <summary>
/// Bundled and remote Sherpaw URL rules. Stateless so the shared test project
/// can cover it without a Godot runtime.
/// </summary>
internal static partial class KirieSherpawAssets
{
    /// <summary>
    /// Serves only Sherpaw model assets from the renderer build directory.
    /// </summary>
    [GeneratedRegex(@"^/(?:preload-[\w-]+\.data|preload\.js-[\w-]+\.metadata)$")]
    private static partial Regex BundledAssetName();

    /// <summary>
    /// Whether an <c>airi-sherpaw://assets/...</c> request targets a bundled
    /// model file. Rejects anything else (including traversal) with 404, as
    /// in <c>setupSherpawModelAssetsProtocol</c>.
    /// </summary>
    public static bool IsBundledAssetPath(string path)
    {
        return BundledAssetName().IsMatch(path);
    }

    /// <summary>
    /// Whether an <c>airi-sherpaw://...</c> URL is servable: host
    /// <c>assets</c> plus a bundled asset path.
    /// </summary>
    public static bool IsServableBundledUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        return StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "airi-sherpaw")
            && StringComparer.Ordinal.Equals(parsed.Host, "assets")
            && IsBundledAssetPath(parsed.AbsolutePath);
    }

    /// <summary>
    /// Resolves a servable bundled URL to its file under the renderer
    /// directory, or null when the URL is not servable. The handler reads
    /// the renderer directory per request, so windows always serve the root
    /// they load from.
    /// </summary>
    public static string? ResolveBundledAssetFile(string rendererDirectory, string url)
    {
        if (!IsServableBundledUrl(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            return null;
        }

        var filename = parsed.AbsolutePath.TrimStart('/');
        return Path.Combine(rendererDirectory, "assets", filename);
    }

    /// <summary>
    /// Parses an <c>airi-model://assets/&lt;id&gt;/&lt;revision&gt;/&lt;file&gt;</c>
    /// URL. Returns null for any other shape (wrong host, extra segments,
    /// missing parts), matching the protocol guard in
    /// <c>setupSherpawModelAssets</c>.
    /// </summary>
    public static (string Id, string Revision, string File)? ParseModelUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || !StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "airi-model")
            || !StringComparer.Ordinal.Equals(parsed.Host, "assets"))
        {
            return null;
        }

        var segments = parsed.AbsolutePath.Trim('/').Split('/');
        if (segments.Length != 3
            || segments.Any(segment => segment.Length == 0))
        {
            return null;
        }

        return (segments[0], segments[1], segments[2]);
    }

    /// <summary>
    /// Whether a parsed model URL names a file the catalog actually lists at
    /// that revision.
    /// </summary>
    public static bool IsServedModelFile(
        IEnumerable<KirieModelAssetEntry> catalog,
        string id,
        string revision,
        string file)
    {
        var model = catalog.FirstOrDefault(candidate => candidate.Id == id);
        return model is not null
            && model.Revision == revision
            && model.Files.Any(candidate => candidate.Name == file);
    }

    /// <summary>
    /// Validates a model catalog the way <c>ModelAssetRepository</c> does:
    /// unique ids, at least one file per model, unique file names matching
    /// <c>/^[a-z0-9][\w.-]*$/i</c>.
    /// </summary>
    public static void ValidateCatalog(IEnumerable<KirieModelAssetEntry> catalog)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var model in catalog)
        {
            if (!ids.Add(model.Id))
            {
                throw new ArgumentException($"Duplicate model asset ID: {model.Id}.");
            }

            if (model.Files.Length == 0
                || model.Files.Select(file => file.Name).Distinct(StringComparer.Ordinal).Count() != model.Files.Length
                || model.Files.Any(file => !IsValidFileName(file.Name)))
            {
                throw new ArgumentException($"Invalid model asset files: {model.Id}.");
            }
        }
    }

    private static bool IsValidFileName(string name)
    {
        if (name.Length == 0 || !char.IsAsciiLetterOrDigit(name[0]))
        {
            return false;
        }

        return name.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-');
    }
}
