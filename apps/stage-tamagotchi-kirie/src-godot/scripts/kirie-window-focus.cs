/// <summary>
/// Window focus decisions for automation runs.
///
/// Port of Electron's <c>src/main/libs/electron/focus.ts</c>
/// (<c>isWindowFocusIgnored</c>, <c>showWindow</c>, <c>focusWindow</c>).
/// <c>APP_IGNORE_FOCUS</c> opts in when set to any value except <c>0</c>;
/// automation (for example Vishot, testing-audio, agent-browser) sets it so
/// the app never steals focus from the user.
///
/// The Electron calls map onto Godot windows in the host wiring: an ignored
/// window is shown without activating (make it visible but skip
/// <c>GrabFocus</c> and keep it from moving to the front); a normal window
/// is shown and given focus. This file holds only the decision; see the
/// wiring snippet in <c>kirie-host-bootstrap.cs</c>.
/// </summary>
internal enum KirieWindowShowMode
{
    /// <summary>Show the window and give it focus.</summary>
    Show,
    /// <summary>Show the window without focus; the app does not activate.</summary>
    ShowInactive,
}

internal static class KirieWindowFocus
{
    public const string IgnoreFocusVariable = "APP_IGNORE_FOCUS";

    /// <summary>Tells whether windows must open without focus.</summary>
    public static bool IsFocusIgnored(IReadOnlyDictionary<string, string?>? env)
    {
        return env is not null
            && env.TryGetValue(IgnoreFocusVariable, out var value)
            && !string.IsNullOrEmpty(value)
            && value != "0";
    }

    /// <summary>
    /// Mirrors <c>showWindow</c>: how to show a window under this environment.
    /// </summary>
    public static KirieWindowShowMode ResolveShowMode(IReadOnlyDictionary<string, string?>? env)
    {
        return IsFocusIgnored(env) ? KirieWindowShowMode.ShowInactive : KirieWindowShowMode.Show;
    }

    /// <summary>
    /// Mirrors <c>focusWindow</c>: whether showing the window also gives it
    /// focus. Returns false when focus is ignored (the window only shows).
    /// </summary>
    public static bool ResolveTakesFocus(IReadOnlyDictionary<string, string?>? env)
    {
        return !IsFocusIgnored(env);
    }
}
