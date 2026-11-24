/// <summary>
/// Detects the Wayland Ozone backend for the host's Chromium flags.
///
/// Direct port of Electron's <c>src/main/app/ozone.ts</c>
/// (<c>resolveIsWayland</c>). Explicit command-line switches win over the
/// session environment; an explicit <c>auto</c> counts as unresolved and
/// falls through to the environment, because Chromium may still inherit
/// Wayland variables from a Wayland desktop while running through XWayland.
/// See the Wayland/ozone handling in <c>kirie-host-bootstrap.cs</c> for how
/// this feeds the Linux GPU switch plan.
/// </summary>
internal static class KirieOzone
{
    /// <summary>
    /// Resolves whether the host runs under the Wayland Ozone backend.
    /// </summary>
    /// <param name="explicitOzonePlatform">Value of the --ozone-platform switch, if present.</param>
    /// <param name="ozonePlatformHint">Value of the --ozone-platform-hint switch, if present.</param>
    /// <param name="env">Session environment (WAYLAND_DISPLAY, XDG_SESSION_TYPE).</param>
    public static bool ResolveIsWayland(
        string? explicitOzonePlatform,
        string? ozonePlatformHint,
        IReadOnlyDictionary<string, string?>? env)
    {
        if (!string.IsNullOrEmpty(explicitOzonePlatform) && explicitOzonePlatform != "auto")
        {
            return explicitOzonePlatform == "wayland";
        }

        if (!string.IsNullOrEmpty(ozonePlatformHint) && ozonePlatformHint != "auto")
        {
            return ozonePlatformHint == "wayland";
        }

        if (env is null)
        {
            return false;
        }

        env.TryGetValue("WAYLAND_DISPLAY", out var waylandDisplay);
        env.TryGetValue("XDG_SESSION_TYPE", out var sessionType);
        return !string.IsNullOrEmpty(waylandDisplay) || sessionType == "wayland";
    }
}
