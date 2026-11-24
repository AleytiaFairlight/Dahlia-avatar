/// <summary>
/// Tells whether a window opens its developer tools when it is created.
///
/// Port of Electron's <c>src/main/libs/electron/devtools.ts</c>
/// (<c>shouldOpenDevTools</c>). <c>APP_DEBUG</c> and
/// <c>MAIN_APP_DEBUG</c> opt in when set to any value except <c>0</c>;
/// either flag set to <c>0</c> opts out and wins over the other flag and
/// over development mode.
/// </summary>
internal static class KirieDevToolsPolicy
{
    /// <param name="isDev">Whether this is a development (debug) run.</param>
    /// <param name="env">Process environment.</param>
    public static bool ShouldOpenDevTools(bool isDev, IReadOnlyDictionary<string, string?>? env)
    {
        string? appDebug = null;
        string? mainAppDebug = null;
        env?.TryGetValue("APP_DEBUG", out appDebug);
        env?.TryGetValue("MAIN_APP_DEBUG", out mainAppDebug);

        if (appDebug == "0" || mainAppDebug == "0")
        {
            return false;
        }

        return isDev || !string.IsNullOrEmpty(appDebug) || !string.IsNullOrEmpty(mainAppDebug);
    }
}
