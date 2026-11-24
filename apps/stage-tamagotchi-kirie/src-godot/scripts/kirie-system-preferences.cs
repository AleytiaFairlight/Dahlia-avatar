using Eventa;
using Godot;

/// <summary>
/// System preferences parity for the Kirie host: media access status,
/// media access prompts, Accessibility trust, and privacy pane links. A port
/// of Electron's
/// <c>src/main/services/electron/system-preferences.ts</c>.
///
/// Differences from Electron:
/// - Electron reads live OS consent through <c>systemPreferences</c>.
///   Godot exposes no consent APIs, so macOS and Windows queries go through
///   injectable native hooks (defaulting to <c>not-determined</c>) until a
///   native bridge lands; Linux always answers <c>not-determined</c>, as in
///   Electron.
/// - Only macOS asks for Accessibility; other platforms report trusted, as in
///   Electron's <c>isTrustedAccessibilityClient</c> handler.
/// - Privacy pane links match Electron exactly; opening them uses
///   <c>OS.ShellOpen</c> instead of <c>shell.openExternal</c>.
/// </summary>
internal static class KirieSystemPreferences
{
    public const string StatusNotDetermined = "not-determined";

    /// <summary>
    /// The settings URL of each privacy pane. Windows has no Accessibility
    /// or Screen Recording consent, so it has only the microphone pane.
    /// Linux has no privacy panes.
    /// </summary>
    public static string? ResolvePrivacySettingsUrl(bool isMacOS, bool isWindows, string? pane)
    {
        if (isMacOS)
        {
            return pane switch
            {
                "microphone" => "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone",
                "accessibility" => "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility",
                "screen" => "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture",
                _ => null,
            };
        }

        if (isWindows && pane == "microphone")
        {
            return "ms-settings:privacy-microphone";
        }

        return null;
    }

    /// <summary>
    /// The media access status. Linux always answers
    /// <c>not-determined</c>; other platforms ask the injected native hook
    /// (Electron: <c>systemPreferences.getMediaAccessStatus</c>).
    /// </summary>
    public static string GetMediaAccessStatus(
        bool isLinux,
        string? kind,
        Func<string, string>? nativeHook = null)
    {
        if (isLinux || string.IsNullOrEmpty(kind))
        {
            return StatusNotDetermined;
        }

        return nativeHook?.Invoke(kind) ?? StatusNotDetermined;
    }

    /// <summary>
    /// Prompts for media access. Linux never prompts (Electron resolves
    /// false); other platforms use the injected native hook.
    /// </summary>
    public static bool AskForMediaAccess(
        bool isLinux,
        string? kind,
        Func<string, bool>? nativeHook = null)
    {
        if (isLinux || string.IsNullOrEmpty(kind))
        {
            return false;
        }

        return nativeHook?.Invoke(kind) ?? false;
    }

    /// <summary>
    /// Whether the app is a trusted Accessibility client. Only macOS gates
    /// the global shortcut hook on this; other platforms report trusted.
    /// </summary>
    public static bool IsTrustedAccessibilityClient(
        bool isMacOS,
        bool prompt,
        Func<bool, bool>? nativeHook = null)
    {
        if (!isMacOS)
        {
            return true;
        }

        return nativeHook?.Invoke(prompt) ?? false;
    }
}

internal static class KirieSystemPreferencesEvents
{
    public static readonly InvokeEventDefinition<string, string[]> GetMediaAccessStatus =
        new("eventa:invoke:electron:system-preferences:get-media-access-status");

    public static readonly InvokeEventDefinition<bool, string[]> AskForMediaAccess =
        new("eventa:invoke:electron:system-preferences:ask-for-media-access");

    public static readonly InvokeEventDefinition<bool, bool[]> IsTrustedAccessibilityClient =
        new("eventa:invoke:electron:system-preferences:is-trusted-accessibility-client");

    public static readonly InvokeEventDefinition<EmptyPayload, string[]> OpenPrivacySettings =
        new("eventa:invoke:electron:system-preferences:open-privacy-settings");
}

/// <summary>
/// Answers the renderer's system preference calls. Native hooks default to
/// the denied/unknown answers until a native bridge lands (see the
/// coordinator wiring snippet).
/// </summary>
internal sealed class KirieSystemPreferencesService : IDisposable
{
    private readonly Func<string, string>? _mediaStatusHook;
    private readonly Func<string, bool>? _askForAccessHook;
    private readonly Func<bool, bool>? _accessibilityHook;
    private readonly List<IDisposable> _registrations = [];
    private bool _disposed;

    public KirieSystemPreferencesService(
        Func<string, string>? mediaStatusHook = null,
        Func<string, bool>? askForAccessHook = null,
        Func<bool, bool>? accessibilityHook = null)
    {
        _mediaStatusHook = mediaStatusHook;
        _askForAccessHook = askForAccessHook;
        _accessibilityHook = accessibilityHook;
    }

    public IDisposable Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var registrations = new List<IDisposable>
        {
            context.RegisterInvokeHandler(
                KirieSystemPreferencesEvents.GetMediaAccessStatus,
                (string[] kinds, CancellationToken _) => Task.FromResult(
                    KirieSystemPreferences.GetMediaAccessStatus(
                        OperatingSystem.IsLinux(), kinds?.FirstOrDefault(), _mediaStatusHook))),
            context.RegisterInvokeHandler(
                KirieSystemPreferencesEvents.AskForMediaAccess,
                (string[] kinds, CancellationToken _) => Task.FromResult(
                    KirieSystemPreferences.AskForMediaAccess(
                        OperatingSystem.IsLinux(), kinds?.FirstOrDefault(), _askForAccessHook))),
            context.RegisterInvokeHandler(
                KirieSystemPreferencesEvents.IsTrustedAccessibilityClient,
                (bool[] request, CancellationToken _) => Task.FromResult(
                    KirieSystemPreferences.IsTrustedAccessibilityClient(
                        OperatingSystem.IsMacOS(), request?.FirstOrDefault() ?? false, _accessibilityHook))),
            context.RegisterInvokeHandler(
                KirieSystemPreferencesEvents.OpenPrivacySettings,
                (string[] request, CancellationToken _) =>
                {
                    var url = KirieSystemPreferences.ResolvePrivacySettingsUrl(
                        OperatingSystem.IsMacOS(), OperatingSystem.IsWindows(), request?.FirstOrDefault());
                    if (!string.IsNullOrEmpty(url))
                    {
                        OS.ShellOpen(url);
                    }

                    return Task.FromResult(new EmptyPayload());
                }),
        };
        return new KirieSystemPreferencesAttachment(registrations);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
    }

    private sealed class KirieSystemPreferencesAttachment(List<IDisposable> registrations) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var registration in registrations)
            {
                registration.Dispose();
            }
        }
    }
}
