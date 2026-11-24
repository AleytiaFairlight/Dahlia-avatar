using System.Net;
using System.Text;

/// <summary>File a static asset request resolved to.</summary>
internal sealed class AiriStaticAssetResolveResult
{
    public bool Ok { get; }
    public string? FilePath { get; }
    public long Size { get; }
    public DateTimeOffset Mtime { get; }
    public AiriHttpError? Error { get; }

    private AiriStaticAssetResolveResult(bool ok, string? filePath, long size, DateTimeOffset mtime, AiriHttpError? error)
    {
        Ok = ok;
        FilePath = filePath;
        Size = size;
        Mtime = mtime;
        Error = error;
    }

    public static AiriStaticAssetResolveResult Found(string filePath, long size, DateTimeOffset mtime)
    {
        return new AiriStaticAssetResolveResult(true, filePath, size, mtime, null);
    }

    public static AiriStaticAssetResolveResult Failed(AiriHttpError error)
    {
        return new AiriStaticAssetResolveResult(false, null, 0, DateTimeOffset.MinValue, error);
    }
}

/// <summary>Transport-free outcome of handling one static asset request.</summary>
internal sealed record AiriStaticAssetRouteOutcome(
    int StatusCode,
    string? FilePath,
    long? Size,
    DateTimeOffset? Mtime,
    string? ErrorBody);

/// <summary>
/// Secured extension static asset route handler.
///
/// Port of Electron's
/// <c>src/main/services/airi/http-server/static-assets/route.ts</c>
/// (<c>createStaticAssetRoute</c>): the same GET/HEAD-only gate, the same
/// route parsing and cookie auth, the same session refresh on success, and
/// the same security headers on every response.
///
/// Differences from Electron:
/// - The h3 <c>eventHandler</c> is split in two: <see cref="HandleAsync"/>
///   makes the auth/resolve decision without sockets (unit-testable), and
///   <see cref="ServeAsync"/> writes the <see cref="HttpListenerResponse"/>.
/// - h3's <c>serveStatic</c> (etag, conditional GET, byte ranges) has no
///   host equivalent, so this file implements its subset directly: a quoted
///   <c>"sizeHex-mtimeMsHex"</c> ETag like h3's, <c>If-None-Match</c> /
///   <c>If-Modified-Since</c> short-circuiting to 304, single-range
///   <c>bytes=</c> support (206, 416 when unsatisfiable), HEAD with headers
///   and no body. Multi-range requests are answered with the full 200 body.
/// - Error bodies are the client-safe message as plain text; h3 serializes
///   its <c>HTTPError</c> as JSON instead.
/// - <c>getType</c> receives the lowercase extension with its dot
///   (for example <c>.wasm</c>), as in Electron.
/// </summary>
internal sealed class AiriStaticAssetRouteHandler
{
    public static readonly IReadOnlyDictionary<string, string> SecurityHeaders =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Cache-Control"] = "no-store",
            ["Referrer-Policy"] = "no-referrer",
            ["X-Content-Type-Options"] = "nosniff",
        };

    private readonly Func<string, string, string, string?, Task<AiriStaticAssetValidationResult>> _authorize;
    private readonly Func<string, AiriStaticAssetSession?> _refreshSession;
    private readonly Func<string, string, Task<AiriStaticAssetResolveResult>> _resolveAsset;
    private readonly Func<string, string?>? _getType;

    public AiriStaticAssetRouteHandler(
        Func<string, string, string, string?, Task<AiriStaticAssetValidationResult>> authorize,
        Func<string, AiriStaticAssetSession?> refreshSession,
        Func<string, string, Task<AiriStaticAssetResolveResult>> resolveAsset,
        Func<string, string?>? getType = null)
    {
        _authorize = authorize;
        _refreshSession = refreshSession;
        _resolveAsset = resolveAsset;
        _getType = getType;
    }

    /// <summary>
    /// Authorizes and resolves one request without touching sockets.
    /// <c>method</c> is the HTTP verb, <c>pathname</c> the URL path without
    /// query or hash, <c>cookieHeader</c> the raw Cookie header value.
    /// </summary>
    public async Task<AiriStaticAssetRouteOutcome> HandleAsync(
        string method,
        string pathname,
        string? cookieHeader,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
        {
            var notAllowed = new AiriHttpError(405, "EXTENSION_ASSET_METHOD_NOT_ALLOWED", "Method Not Allowed");
            return new AiriStaticAssetRouteOutcome(notAllowed.Status, null, null, null, notAllowed.ClientMessage);
        }

        var request = AiriStaticAssetPaths.ParseStaticAssetRequestPath(pathname);
        if (request is null)
        {
            var invalid = new AiriHttpError(
                401,
                "EXTENSION_ASSET_REQUEST_INVALID",
                "Unauthorized",
                "required extensionId, assetSessionId, or assetPath is missing");
            return new AiriStaticAssetRouteOutcome(invalid.Status, null, null, null, invalid.ClientMessage);
        }

        var cookieValue = FindCookieValue(cookieHeader, AiriStaticAssetSessionStore.CreateCookieName(request.AssetSessionId));
        var auth = await _authorize(request.ExtensionId, request.AssetSessionId, request.AssetPath, cookieValue)
            .ConfigureAwait(false);
        if (!auth.Ok || auth.Error is not null)
        {
            var denied = auth.Error ?? new AiriHttpError(401, "EXTENSION_ASSET_UNAUTHORIZED", "Unauthorized");
            return new AiriStaticAssetRouteOutcome(denied.Status, null, null, null, denied.ClientMessage);
        }

        _refreshSession(request.AssetSessionId);

        var resolved = await _resolveAsset(request.ExtensionId, request.AssetPath).ConfigureAwait(false);
        if (!resolved.Ok || resolved.Error is not null || resolved.FilePath is null)
        {
            var missing = resolved.Error ?? new AiriHttpError(404, "EXTENSION_ASSET_NOT_FOUND", "Not Found");
            return new AiriStaticAssetRouteOutcome(missing.Status, null, null, null, missing.ClientMessage);
        }

        return new AiriStaticAssetRouteOutcome(200, resolved.FilePath, resolved.Size, resolved.Mtime, null);
    }

    /// <summary>Handles one listener request: decision, headers, and file body.</summary>
    public async Task ServeAsync(HttpListenerContext context, CancellationToken cancellationToken = default)
    {
        var request = context.Request;
        var response = context.Response;

        foreach (var (name, value) in SecurityHeaders)
        {
            response.Headers[name] = value;
        }

        var outcome = await HandleAsync(request.HttpMethod, request.Url?.AbsolutePath ?? string.Empty, request.Headers["Cookie"], cancellationToken)
            .ConfigureAwait(false);

        if (outcome.StatusCode != 200 || outcome.FilePath is null)
        {
            await WriteErrorAsync(response, outcome.StatusCode, outcome.ErrorBody ?? AiriHttpError.DefaultHttpMessage(outcome.StatusCode), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var size = outcome.Size ?? 0;
        var mtime = outcome.Mtime ?? DateTimeOffset.UtcNow;
        var extension = Path.GetExtension(outcome.FilePath).ToLowerInvariant();
        response.ContentType = ResolveContentType(extension);
        var etag = CreateETag(size, mtime);
        response.Headers["ETag"] = etag;
        response.Headers["Last-Modified"] = FormatHttpDate(mtime);
        response.Headers["Accept-Ranges"] = "bytes";

        if (IsNotModified(request, etag, mtime))
        {
            response.StatusCode = 304;
            response.ContentLength64 = 0;
            return;
        }

        var isHead = string.Equals(request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase);
        var rangeHeader = isHead ? null : request.Headers["Range"];
        if (IsSingleByteRange(rangeHeader))
        {
            if (TryParseRange(rangeHeader!, size, out var offset, out var length))
            {
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes {offset}-{offset + length - 1}/{size}";
                response.ContentLength64 = length;
                await WriteFileRangeAsync(response, outcome.FilePath, offset, length, cancellationToken).ConfigureAwait(false);
                return;
            }

            // A present but unsatisfiable byte range: h3 answers 416.
            response.StatusCode = 416;
            response.Headers["Content-Range"] = $"bytes */{size}";
            await WriteErrorAsync(response, 416, AiriHttpError.DefaultHttpMessage(416), cancellationToken).ConfigureAwait(false);
            return;
        }

        response.StatusCode = 200;
        response.ContentLength64 = size;
        if (isHead)
        {
            return;
        }

        await WriteFileRangeAsync(response, outcome.FilePath, 0, size, cancellationToken).ConfigureAwait(false);
    }

    internal static string? FindCookieValue(string? cookieHeader, string cookieName)
    {
        if (string.IsNullOrEmpty(cookieHeader))
        {
            return null;
        }

        foreach (var part in cookieHeader.Split(';'))
        {
            var pair = part.Trim();
            var equals = pair.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            if (!string.Equals(pair.Substring(0, equals).Trim(), cookieName, StringComparison.Ordinal))
            {
                continue;
            }

            var value = pair.Substring(equals + 1).Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value.Substring(1, value.Length - 2);
            }

            return value;
        }

        return null;
    }

    internal static string CreateETag(long size, DateTimeOffset mtime)
    {
        return $"\"{size:x}-{mtime.ToUnixTimeMilliseconds():x}\"";
    }

    internal static string FormatHttpDate(DateTimeOffset value)
    {
        var truncated = new DateTimeOffset(
            value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, TimeSpan.Zero);
        return truncated.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    }

    private string ResolveContentType(string extension)
    {
        var custom = _getType?.Invoke(extension);
        if (!string.IsNullOrEmpty(custom))
        {
            return custom;
        }

        return AiriStaticAssetMimeTypes.Lookup(extension) ?? "application/octet-stream";
    }

    private static bool IsNotModified(HttpListenerRequest request, string etag, DateTimeOffset mtime)
    {
        var noneMatch = request.Headers["If-None-Match"];
        if (!string.IsNullOrEmpty(noneMatch))
        {
            var cleaned = noneMatch.Trim();
            if (cleaned == "*" || cleaned.Split(',').Any(tag => string.Equals(tag.Trim(), etag, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        var modifiedSince = request.Headers["If-Modified-Since"];
        if (!string.IsNullOrEmpty(modifiedSince)
            && DateTimeOffset.TryParse(modifiedSince, out var since)
            && TruncateToSeconds(mtime) <= TruncateToSeconds(since))
        {
            return true;
        }

        return false;
    }

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
    {
        return new DateTimeOffset(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, TimeSpan.Zero);
    }

    private static bool IsSingleByteRange(string? header)
    {
        return !string.IsNullOrEmpty(header)
            && header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)
            && !header.Contains(',');
    }

    private static bool TryParseRange(string header, long size, out long offset, out long length)
    {
        offset = 0;
        length = 0;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = header.Substring("bytes=".Length).Trim();

        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var first = spec.Substring(0, dash).Trim();
        var last = spec.Substring(dash + 1).Trim();
        if (first.Length == 0)
        {
            // Suffix range: the last N bytes.
            if (!long.TryParse(last, out var suffix) || suffix <= 0)
            {
                return false;
            }

            length = Math.Min(suffix, size);
            offset = size - length;
            return length > 0;
        }

        if (!long.TryParse(first, out offset) || offset < 0 || offset >= size)
        {
            return false;
        }

        if (last.Length == 0)
        {
            length = size - offset;
            return true;
        }

        if (!long.TryParse(last, out var end) || end < offset)
        {
            return false;
        }

        length = Math.Min(end, size - 1) - offset + 1;
        return length > 0;
    }

    private static async Task WriteFileRangeAsync(
        HttpListenerResponse response,
        string filePath,
        long offset,
        long length,
        CancellationToken cancellationToken)
    {
        using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        file.Seek(offset, SeekOrigin.Begin);
        var remaining = length;
        var buffer = new byte[64 * 1024];
        while (remaining > 0)
        {
            var wanted = (int)Math.Min(buffer.Length, remaining);
            var read = await file.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await response.OutputStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            remaining -= read;
        }
    }

    private static async Task WriteErrorAsync(
        HttpListenerResponse response,
        int statusCode,
        string message,
        CancellationToken cancellationToken)
    {
        response.StatusCode = statusCode;
        response.ContentType = "text/plain; charset=utf-8";
        var body = Encoding.UTF8.GetBytes(message);
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Content types for served extension assets.
///
/// Electron relies on h3's bundled mime database plus four overrides; the
/// BCL ships no equivalent table, so this file carries the overrides plus a
/// minimal table for common web assets. Callers keep the
/// <c>getType</c> hook for anything else.
/// </summary>
internal static class AiriStaticAssetMimeTypes
{
    private static readonly Dictionary<string, string> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        [".wasm"] = "application/wasm",
        [".avif"] = "image/avif",
        [".heic"] = "image/heic",
        [".heif"] = "image/heif",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".js"] = "text/javascript",
        [".mjs"] = "text/javascript",
        [".cjs"] = "text/javascript",
        [".css"] = "text/css",
        [".json"] = "application/json",
        [".map"] = "application/json",
        [".webmanifest"] = "application/manifest+json",
        [".txt"] = "text/plain",
        [".xml"] = "application/xml",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
        [".eot"] = "application/vnd.ms-fontobject",
        [".mp4"] = "video/mp4",
        [".webm"] = "video/webm",
        [".mp3"] = "audio/mpeg",
        [".wav"] = "audio/wav",
        [".ogg"] = "audio/ogg",
        [".pdf"] = "application/pdf",
    };

    public static string? Lookup(string extension)
    {
        return Table.TryGetValue(extension, out var contentType) ? contentType : null;
    }
}
