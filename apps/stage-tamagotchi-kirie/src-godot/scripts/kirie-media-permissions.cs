/// <summary>
/// Media and device permission parity for the Kirie host: the audio-only
/// allowlist, desktop-capture gating, and HID game-controller filtering. A
/// port of Electron's
/// <c>src/main/services/electron/media-permissions.ts</c>
/// (<c>shouldGrantElectronPermission</c>,
/// <c>shouldGrantAudioCapturePermission</c>,
/// <c>shouldGrantDevicePermission</c>).
///
/// Differences from Electron:
/// - Electron answers from session permission-request/check callbacks with
///   the Chromium webContents URL and requesting origins. Kirie CEF surfaces
///   permission requests through <c>KirieClient.PermissionRequested</c> with
///   a string origin, so this file is the pure policy; the wiring snippet
///   shows how to extend <c>WebViewPermissionHandler</c> with it.
/// - <c>res://</c> (the bundled renderer origin) counts as local, alongside
///   Electron's file URLs and loopback HTTP. Anything else is remote.
/// - Desktop capture stays denied until a renderer authorizes a source, as in
///   Electron; Kirie has no <c>setDisplayMediaRequestHandler</c> picker yet,
///   so the gate is reported unwired (always denied) until it lands.
/// </summary>
internal sealed record KirieHidCollection(int UsagePage, int Usage);

internal static class KirieMediaPermissionPolicy
{
    public const int GenericDesktopUsagePage = 0x01;

    private static readonly HashSet<int> GameControllerUsages = [0x04, 0x05, 0x08];

    private static readonly HashSet<string> LocalAppPermissions = new(StringComparer.Ordinal)
    {
        "display-capture",
        "clipboard-sanitized-write",
        "hid",
    };

    /// <summary>
    /// Whether a URL belongs to an AIRI-owned page: file URLs, loopback HTTP,
    /// and the bundled <c>res://</c> renderer origin. A port of Electron's
    /// <c>isLocalAppURL</c> (file + loopback) extended with the Kirie origin.
    /// </summary>
    public static bool IsLocalAppUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "file")
            || StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "res"))
        {
            return true;
        }

        if (!StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "http")
            && !StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "https"))
        {
            return false;
        }

        var host = parsed.Host.Trim('[', ']').ToLowerInvariant();
        return host is "localhost"
            || host.EndsWith(".localhost", StringComparison.Ordinal)
            || host is "::1"
            || IsLoopbackV4(host);
    }

    /// <summary>
    /// Whether Electron described an audio-only media permission operation.
    /// </summary>
    public static bool IsAudioMediaPermission(
        string permission,
        IReadOnlyList<string>? mediaTypes,
        string? mediaType)
    {
        if (permission != "media")
        {
            return false;
        }

        if (mediaTypes is { Count: > 0 })
        {
            return mediaTypes.Contains("audio") && !mediaTypes.Contains("video");
        }

        return mediaType == "audio";
    }

    /// <summary>
    /// Whether Electron described a desktop capture operation of any kind.
    /// Desktop capture arrives as the <c>media</c> permission with no media
    /// types at all, which is how it is told apart from device capture.
    /// </summary>
    public static bool IsDesktopCaptureMediaPermission(string permission, IReadOnlyList<string>? mediaTypes)
    {
        return permission == "media" && (mediaTypes is null || mediaTypes.Count == 0);
    }

    /// <summary>
    /// Whether every supplied requester identity is local to AIRI. Falls back
    /// to the contents URL when no explicit identity is present, as in
    /// Electron's <c>shouldGrantLocalAppPermission</c>.
    /// </summary>
    public static bool IsLocalRequest(
        string? contentsUrl,
        IEnumerable<string?> requesterUrls)
    {
        var usable = requesterUrls
            .Where(url => !string.IsNullOrEmpty(url) && url != "null")
            .ToList();
        if (usable.Count > 0)
        {
            return usable.All(url => IsLocalAppUrl(url));
        }

        return IsLocalAppUrl(contentsUrl);
    }

    /// <summary>
    /// Whether an Electron media operation is an AIRI-owned audio-only
    /// request. A port of <c>shouldGrantAudioCapturePermission</c>.
    /// </summary>
    public static bool ShouldGrantAudioCapturePermission(
        string? contentsUrl,
        string permission,
        string? requestingOrigin,
        IEnumerable<string?> detailUrls,
        IReadOnlyList<string>? mediaTypes,
        string? mediaType)
    {
        return IsAudioMediaPermission(permission, mediaTypes, mediaType)
            && IsLocalRequest(contentsUrl, [requestingOrigin, .. detailUrls]);
    }

    /// <summary>
    /// Applies AIRI's allowlist to an Electron session permission operation.
    /// Unknown or unreviewed categories stay denied. Desktop capture resolves
    /// back to the reviewed <c>display-capture</c> entry and additionally
    /// requires an authorized source. A port of
    /// <c>shouldGrantElectronPermission</c>.
    /// </summary>
    public static bool ShouldGrantElectronPermission(
        string? contentsUrl,
        string permission,
        string? requestingOrigin,
        IEnumerable<string?> detailUrls,
        IReadOnlyList<string>? mediaTypes,
        string? mediaType,
        Func<bool>? isDesktopCaptureAuthorized = null)
    {
        if (ShouldGrantAudioCapturePermission(
                contentsUrl, permission, requestingOrigin, detailUrls, mediaTypes, mediaType))
        {
            return true;
        }

        var isDesktopCapture = IsDesktopCaptureMediaPermission(permission, mediaTypes);
        if (isDesktopCapture && !(isDesktopCaptureAuthorized?.Invoke() ?? false))
        {
            return false;
        }

        var allowlistPermission = isDesktopCapture ? "display-capture" : permission;
        return LocalAppPermissions.Contains(allowlistPermission)
            && IsLocalRequest(contentsUrl, [requestingOrigin, .. detailUrls]);
    }

    /// <summary>
    /// Whether a device is a game controller: a HID collection on the generic
    /// desktop page with a joystick, game pad, or multi-axis usage.
    /// </summary>
    public static bool IsGameController(IEnumerable<KirieHidCollection> collections)
    {
        return collections.Any(collection =>
            collection.UsagePage == GenericDesktopUsagePage
            && GameControllerUsages.Contains(collection.Usage));
    }

    /// <summary>
    /// Grants device access only to game controllers requested by an
    /// AIRI-owned page. A port of <c>shouldGrantDevicePermission</c>.
    /// </summary>
    public static bool ShouldGrantDevicePermission(
        string deviceType,
        string origin,
        IEnumerable<KirieHidCollection> collections)
    {
        return deviceType == "hid"
            && IsLocalAppUrl(origin)
            && IsGameController(collections);
    }

    private static bool IsLoopbackV4(string host)
    {
        var parts = host.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out var first) || first != 127)
        {
            return false;
        }

        return parts.Skip(1).All(part => byte.TryParse(part, out _));
    }
}
