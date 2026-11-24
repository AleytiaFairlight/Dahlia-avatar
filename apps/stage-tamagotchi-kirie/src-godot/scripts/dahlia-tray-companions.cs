using Eventa;
using GdKirie.EventaAdapter;
using Godot;

/// <summary>
/// App-icon visibility contracts. Mirrors electronAppIconGet and electronAppIconSet:
/// the Electron tray answers whether the macOS Dock / Windows taskbar icon is
/// hidden and applies the opt-in preference. The Kirie host persists the same
/// preference and answers the same invokes; Godot exposes no dock or taskbar
/// icon API, so hiding itself is a documented no-op (see TrayAppIconService).
/// </summary>
internal static class TrayAppIconEvents
{
    public static readonly InvokeEventDefinition<bool, EmptyPayload> Get =
        new("eventa:invoke:electron:app-icon:get");
    public static readonly InvokeEventDefinition<bool, bool> Set =
        new("eventa:invoke:electron:app-icon:set");

    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                Get,
                KirieI18nJsonContext.Default.Boolean,
                AiriDesktopJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                Set,
                KirieI18nJsonContext.Default.Boolean,
                KirieI18nJsonContext.Default.Boolean);
    }
}

/// <summary>
/// Persists the opt-in hideAppIcon preference and answers the renderer invokes.
/// Mirrors AppIconVisibility in
/// apps/stage-tamagotchi/src/main/windows/shared/app-icon.ts.
///
/// Parity gap: Electron hides the macOS Dock icon and skips taskbar entries on
/// Windows. Godot has no equivalent API, so the host only persists the choice
/// and reports it back; the icon stays visible. The tray remains the way to
/// open windows or quit, matching the intent that the preference keeps the tray
/// as the last visible surface.
/// </summary>
internal sealed class TrayAppIconService : IDisposable
{
    private readonly DahliaAppPreferences _preferences;
    private bool _disposed;

    public TrayAppIconService(string configDirectory)
    {
        _preferences = new DahliaAppPreferences(configDirectory);
        if (_preferences.Current.HideAppIcon)
        {
            Apply(hidden: true);
        }
    }

    internal TrayAppIconService(DahliaAppPreferences preferences)
    {
        _preferences = preferences;
    }

    public bool Hidden => _preferences.Current.HideAppIcon;

    public IDisposable Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var get = context.RegisterInvokeHandler(
            TrayAppIconEvents.Get,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(Hidden));
        var set = context.RegisterInvokeHandler(
            TrayAppIconEvents.Set,
            (bool hidden, CancellationToken _) =>
            {
                SetHidden(hidden);
                return Task.FromResult(Hidden);
            });
        return new Binding(get, set);
    }

    public void Dispose()
    {
        _disposed = true;
    }

    internal void SetHidden(bool hidden)
    {
        if (Hidden == hidden)
        {
            return;
        }

        Apply(hidden);
        _preferences.Update(hideAppIcon: hidden);
    }

    private static void Apply(bool hidden)
    {
        // Godot exposes no dock or taskbar icon API. The preference is kept so a
        // future host (or the Electron host, reading the same file) can honor it.
        GD.Print(hidden
            ? "[tray] App icon hide requested; the Kirie host cannot hide its dock/taskbar icon and keeps it visible."
            : "[tray] App icon show requested.");
    }

    private sealed class Binding(IDisposable first, IDisposable second) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            second.Dispose();
            first.Dispose();
        }
    }
}
