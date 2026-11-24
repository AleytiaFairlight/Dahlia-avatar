using Eventa;
using Godot;

/// <summary>
/// App shell parity for the Kirie host: platform flags, the Wayland check,
/// the user data folder, the app version, and quit. A port of Electron's
/// <c>src/main/services/electron/app.ts</c> (<c>createAppService</c>,
/// <c>createAppVersionService</c>).
///
/// Differences from Electron:
/// - Electron reads <c>app.commandLine</c> switches and <c>process.env</c>.
///   Kirie reads the same environment variables plus an explicit platform
///   override, because the host cannot see Chromium's Ozone switches.
/// - The version comes from the host build metadata
///   (<c>DahliaErrorReports.ReadAppVersion</c>) instead of
///   <c>app.getVersion()</c>; packaging still sets the value the renderer
///   did not bundle.
/// </summary>
internal static class KirieAppService
{
    public static bool IsMacOS() => OperatingSystem.IsMacOS();

    public static bool IsWindows() => OperatingSystem.IsWindows();

    public static bool IsLinux() => OperatingSystem.IsLinux();

    /// <summary>
    /// Whether the app runs on the Wayland backend. Checks explicit platform
    /// switches first, then the session environment. Treats 'auto' as an
    /// unresolved selection and falls through. A port of Electron's
    /// <c>resolveIsWayland</c>.
    /// </summary>
    public static bool ResolveIsWayland(
        string? explicitOzonePlatform,
        string? ozonePlatformHint,
        string? waylandDisplay,
        string? sessionType)
    {
        if (!string.IsNullOrEmpty(explicitOzonePlatform) && explicitOzonePlatform != "auto")
        {
            return explicitOzonePlatform == "wayland";
        }

        if (!string.IsNullOrEmpty(ozonePlatformHint) && ozonePlatformHint != "auto")
        {
            return ozonePlatformHint == "wayland";
        }

        return !string.IsNullOrEmpty(waylandDisplay)
            || StringComparer.Ordinal.Equals(sessionType, "wayland");
    }

    public static bool ResolveIsWaylandFromEnvironment(
        string? explicitOzonePlatform = null,
        string? ozonePlatformHint = null)
    {
        return ResolveIsWayland(
            explicitOzonePlatform,
            ozonePlatformHint,
            OS.GetEnvironment("WAYLAND_DISPLAY"),
            OS.GetEnvironment("XDG_SESSION_TYPE"));
    }
}

internal static class KirieAppEvents
{
    public static readonly InvokeEventDefinition<bool, EmptyPayload> IsMacOS =
        new("eventa:invoke:electron:app:is-macos");

    public static readonly InvokeEventDefinition<bool, EmptyPayload> IsWindows =
        new("eventa:invoke:electron:app:is-windows");

    public static readonly InvokeEventDefinition<bool, EmptyPayload> IsLinux =
        new("eventa:invoke:electron:app:is-linux");

    public static readonly InvokeEventDefinition<bool, EmptyPayload> IsWayland =
        new("eventa:invoke:electron:app:is-wayland");

    public static readonly InvokeEventDefinition<KirieUserDataFolderPayload, EmptyPayload> OpenUserDataFolder =
        new("eventa:invoke:electron:app:open-user-data-folder");

    public static readonly InvokeEventDefinition<string, EmptyPayload> GetVersion =
        new("eventa:invoke:electron:app:get-version");
}

internal sealed record KirieUserDataFolderPayload(string Path);

/// <summary>
/// Answers the renderer's app shell calls. The version defaults to the
/// host's build metadata; quit is answered by the existing
/// <c>QuitApp</c> contract in Main, so this service does not own it.
/// </summary>
internal sealed class KirieAppInfoService : IDisposable
{
    private readonly Func<string?> _readVersion;
    private readonly List<IDisposable> _registrations = [];
    private bool _disposed;

    public KirieAppInfoService(Func<string?>? readVersion = null)
    {
        _readVersion = readVersion ?? DahliaErrorReports.ReadAppVersion;
    }

    public IDisposable Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var registrations = new List<IDisposable>
        {
            context.RegisterInvokeHandler(
                KirieAppEvents.IsMacOS,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(KirieAppService.IsMacOS())),
            context.RegisterInvokeHandler(
                KirieAppEvents.IsWindows,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(KirieAppService.IsWindows())),
            context.RegisterInvokeHandler(
                KirieAppEvents.IsLinux,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(KirieAppService.IsLinux())),
            context.RegisterInvokeHandler(
                KirieAppEvents.IsWayland,
                (EmptyPayload _, CancellationToken _) =>
                    Task.FromResult(KirieAppService.ResolveIsWaylandFromEnvironment())),
            context.RegisterInvokeHandler(
                KirieAppEvents.OpenUserDataFolder,
                (EmptyPayload _, CancellationToken _) =>
                {
                    var path = OS.GetUserDataDir();
                    var opened = OS.ShellOpen(path);
                    if (opened != Error.Ok)
                    {
                        throw new InvalidOperationException($"Could not open the user data folder: {opened}.");
                    }

                    return Task.FromResult(new KirieUserDataFolderPayload(path));
                }),
            context.RegisterInvokeHandler(
                KirieAppEvents.GetVersion,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(_readVersion() ?? "unknown")),
        };
        return new KirieAppInfoAttachment(registrations);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
    }

    private sealed class KirieAppInfoAttachment(List<IDisposable> registrations) : IDisposable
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
