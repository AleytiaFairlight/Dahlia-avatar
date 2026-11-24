/// <summary>
/// Parsed session-scoped plugin asset request route.
/// </summary>
internal sealed record ParsedStaticAssetRequest(string ExtensionId, string AssetSessionId, string AssetPath);

/// <summary>
/// Route path helpers for session-scoped plugin static assets.
///
/// Port of Electron's
/// <c>src/main/services/airi/http-server/static-assets/paths.ts</c>
/// (<c>normalizeStaticAssetPath</c>, <c>parseStaticAssetRequestPath</c>,
/// <c>resolveStaticAssetFilePath</c>, <c>buildMountedStaticAssetPath</c>):
/// the same safe-segment rule (<c>^[\w.+-]+$</c>, ASCII), the same
/// <c>/_airi/extensions/:extensionId/sessions/:assetSessionId/ui/:assetPath</c>
/// route shape, and the same realpath-inside-root resolution that rejects
/// traversal and symlink escapes.
///
/// Differences from Electron:
/// - <c>resolveStaticAssetFilePath</c> is synchronous: the callers serve one
///   small file per request and the CLR file APIs used here are fast enough
///   without the async hop.
/// - Symlink resolution walks every route component through
///   <c>FileSystemInfo.ResolveLinkTarget</c>: the BCL has no single
///   <c>realpath</c> equivalent, and resolving only the final component
///   would miss an escape through a linked parent directory.
/// </summary>
internal static class AiriStaticAssetPaths
{
    public const string PathPrefix = "/_airi/extensions/";

    /// <summary>
    /// Normalizes plugin asset paths into safe forward-slash relative paths,
    /// or null for empty, malformed, or traversal-like input.
    /// </summary>
    public static string? NormalizeStaticAssetPath(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value.Trim().Replace('\\', '/');
        if (normalized.Length == 0)
        {
            return null;
        }

        var segments = new List<string>();
        foreach (var rawSegment in normalized.Split('/'))
        {
            string decodedSegment;
            try
            {
                decodedSegment = Uri.UnescapeDataString(rawSegment).Trim();
            }
            catch
            {
                return null;
            }

            if (decodedSegment.Length == 0)
            {
                continue;
            }

            if (decodedSegment.Contains('/') || decodedSegment.Contains('\\'))
            {
                return null;
            }

            segments.Add(decodedSegment);
        }

        if (segments.Count == 0)
        {
            return null;
        }

        if (segments.Any(segment => segment == "." || segment == ".."))
        {
            return null;
        }

        return string.Join('/', segments);
    }

    /// <summary>
    /// Parses one session-scoped mounted plugin asset request path, or null
    /// when the route is malformed.
    /// </summary>
    public static ParsedStaticAssetRequest? ParseStaticAssetRequestPath(string? pathname)
    {
        if (string.IsNullOrEmpty(pathname) || !pathname.StartsWith(PathPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var remainder = pathname.Substring(PathPrefix.Length);
        if (remainder.Length == 0)
        {
            return null;
        }

        var segments = remainder.Split('/');
        if (segments.Length < 5)
        {
            return null;
        }

        if (segments.Any(segment => segment.Length == 0))
        {
            return null;
        }

        var extensionId = DecodePathSegment(segments[0]);
        var sessionsSegment = DecodePathSegment(segments[1]);
        var assetSessionId = DecodePathSegment(segments[2]);
        var mountSegment = DecodePathSegment(segments[3]);
        var rawAssetPath = string.Join('/', segments.Skip(4));

        if (extensionId is null
            || sessionsSegment is null
            || assetSessionId is null
            || mountSegment is null
            || !IsSafeRouteSegment(extensionId)
            || sessionsSegment != "sessions"
            || !IsSafeRouteSegment(assetSessionId)
            || mountSegment != "ui")
        {
            return null;
        }

        var assetPath = NormalizeStaticAssetPath(rawAssetPath);
        if (assetPath is null)
        {
            return null;
        }

        return new ParsedStaticAssetRequest(extensionId, assetSessionId, assetPath);
    }

    /// <summary>
    /// Resolves a normalized plugin asset path to a real file inside one
    /// plugin root, or null when input is invalid, missing, or resolves
    /// outside the root (including through directory symlinks).
    /// </summary>
    public static string? ResolveStaticAssetFilePath(string rootDir, string assetPath)
    {
        var normalizedAssetPath = NormalizeStaticAssetPath(assetPath);
        if (normalizedAssetPath is null)
        {
            return null;
        }

        string resolvedRoot;
        try
        {
            var rootInfo = new DirectoryInfo(Path.GetFullPath(rootDir));
            if (!rootInfo.Exists)
            {
                return null;
            }

            FileSystemInfo resolvedRootInfo = rootInfo.ResolveLinkTarget(returnFinalTarget: true) ?? rootInfo;
            resolvedRoot = Path.GetFullPath(resolvedRootInfo.FullName);
        }
        catch
        {
            return null;
        }

        string realCandidate;
        try
        {
            realCandidate = ResolveWithinRoot(resolvedRoot, normalizedAssetPath);
            if (realCandidate is null)
            {
                return null;
            }
        }
        catch
        {
            return null;
        }

        var rootPrefix = resolvedRoot + Path.DirectorySeparatorChar;
        if (!string.Equals(realCandidate, resolvedRoot, StringComparison.Ordinal)
            && !realCandidate.StartsWith(rootPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        return realCandidate;
    }

    /// <summary>
    /// Builds a session-scoped mounted plugin asset route path, or null when
    /// any input is unsafe.
    /// </summary>
    public static string? BuildMountedStaticAssetPath(string extensionId, string assetSessionId, string assetPath)
    {
        if (!IsSafeRouteSegment(extensionId) || !IsSafeRouteSegment(assetSessionId))
        {
            return null;
        }

        var normalizedAssetPath = NormalizeStaticAssetPath(assetPath);
        if (normalizedAssetPath is null)
        {
            return null;
        }

        var encodedAssetPath = string.Join('/', normalizedAssetPath.Split('/').Select(Uri.EscapeDataString));
        return $"{PathPrefix}{Uri.EscapeDataString(extensionId)}/sessions/{Uri.EscapeDataString(assetSessionId)}/ui/{encodedAssetPath}";
    }

    private static string? DecodePathSegment(string segment)
    {
        try
        {
            return Uri.UnescapeDataString(segment);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSafeRouteSegment(string segment)
    {
        if (segment.Length == 0 || segment.Contains('/') || segment.Contains('\\'))
        {
            return false;
        }

        foreach (var character in segment)
        {
            var ok = character == '_'
                || character == '.'
                || character == '+'
                || character == '-'
                || (character >= 'a' && character <= 'z')
                || (character >= 'A' && character <= 'Z')
                || (character >= '0' && character <= '9');
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    private static string? ResolveWithinRoot(string resolvedRoot, string normalizedRelative)
    {
        var current = new DirectoryInfo(resolvedRoot);
        var parts = normalizedRelative.Split('/');
        for (var index = 0; index < parts.Length; index++)
        {
            var last = index == parts.Length - 1;
            var nextPath = Path.Combine(current.FullName, parts[index]);
            if (!last)
            {
                var parent = new DirectoryInfo(nextPath);
                if (!parent.Exists)
                {
                    return null;
                }

                if (parent.ResolveLinkTarget(returnFinalTarget: true) is not DirectoryInfo resolvedParent)
                {
                    // A file (or a dangling link) mid-path: realpath fails here.
                    return null;
                }

                current = new DirectoryInfo(Path.GetFullPath(resolvedParent.FullName));
                continue;
            }

            FileSystemInfo file = new FileInfo(nextPath);
            FileSystemInfo directory = new DirectoryInfo(nextPath);
            FileSystemInfo? node = file.Exists ? file : directory.Exists ? directory : null;
            if (node is null)
            {
                return null;
            }

            FileSystemInfo target = node.ResolveLinkTarget(returnFinalTarget: true) ?? node;
            return Path.GetFullPath(target.FullName);
        }

        return null;
    }
}
