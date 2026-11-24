/// <summary>
/// Tells whether a URL belongs to an AIRI-owned local renderer page.
///
/// Port of Electron's <c>src/main/libs/electron/url.ts</c>
/// (<c>isLocalAppURL</c>): packaged pages use the file scheme, and
/// development pages share exactly the dev server origin. Main-process
/// policies use this to tell AIRI pages apart from remote content.
///
/// Kirie extension, documented: packaged Kirie pages are <c>res://</c>
/// URLs (see <c>Main.PageUrl</c>), which Electron never serves, so they
/// count as local too.
/// </summary>
internal static class KirieLocalUrl
{
    /// <param name="rawUrl">URL to check.</param>
    /// <param name="devServerUrl">
    /// Development server URL (Electron's <c>ELECTRON_RENDERER_URL</c>,
    /// Kirie's <c>KIRIE_WEB_URL</c>); its origin is the trusted dev origin.
    /// </param>
    public static bool IsLocalAppUrl(string? rawUrl, string? devServerUrl)
    {
        if (string.IsNullOrEmpty(rawUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var url))
        {
            return false;
        }

        if (url.Scheme == Uri.UriSchemeFile || url.Scheme == "res")
        {
            return true;
        }

        if ((url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrEmpty(devServerUrl)
            && Uri.TryCreate(devServerUrl, UriKind.Absolute, out var dev))
        {
            return string.Equals(url.Scheme, dev.Scheme, StringComparison.Ordinal)
                && string.Equals(url.Authority, dev.Authority, StringComparison.Ordinal);
        }

        return false;
    }
}
