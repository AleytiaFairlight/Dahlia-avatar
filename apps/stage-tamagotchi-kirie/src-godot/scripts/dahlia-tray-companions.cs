using System.Text.Json.Serialization;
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

/// <summary>
/// Tray companion shell (popover) state: the Chat/Controls/Status window by
/// the tray icon. Ports the pin/collapse ownership of the sibling Electron
/// tray popover port (<c>apps/stage-tamagotchi/src/main/windows/tray</c>,
/// channels <c>electronTrayPopover*</c>): the host owns the pin and the
/// collapsed flag so every renderer shows the same shell. Blur-hide (unless
/// pinned) and placement stay with the future popover window manager, which
/// owns engine windows. No engine calls; safe under the test harness.
/// </summary>
internal sealed class TrayCompanionShellCoordinator
{
    public bool Pinned { get; private set; }

    public bool Collapsed { get; private set; }

    /// <summary>
    /// Flips the blur-hide pin, like the Electron toggle-pin handler, and
    /// returns the pin the host kept.
    /// </summary>
    public bool TogglePin(bool pinned)
    {
        Pinned = pinned;
        return Pinned;
    }

    /// <summary>
    /// Collapses the shell header to its compact bar, like the Electron
    /// set-collapsed handler.
    /// </summary>
    public void SetCollapsed(bool collapsed)
    {
        Collapsed = collapsed;
    }
}

internal sealed record TrayPopoverCollapsedPayload(bool Collapsed);

internal static class TrayCompanionShellEvents
{
    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> ClosePopover =
        new("eventa:invoke:electron:windows:tray:close");

    public static readonly InvokeEventDefinition<bool, EmptyPayload> GetPinState =
        new("eventa:invoke:electron:windows:tray:get-pin-state");

    public static readonly InvokeEventDefinition<bool, bool> TogglePin =
        new("eventa:invoke:electron:windows:tray:toggle-pin");

    public static readonly InvokeEventDefinition<EmptyPayload, TrayPopoverCollapsedPayload> SetCollapsed =
        new("eventa:invoke:electron:windows:tray:set-collapsed");

    /// <summary>
    /// The Eventa ids, mirroring the sibling Electron port's shared/eventa
    /// (<c>electronTrayPopoverClose</c>,
    /// <c>electronTrayPopoverGetPinState</c>,
    /// <c>electronTrayPopoverTogglePin</c>,
    /// <c>electronTrayPopoverSetCollapsed</c>). The C# and TypeScript tests
    /// assert these stay in sync (invoke channels use tag + '-send').
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EventIds = new Dictionary<string, string>
    {
        ["close"] = "eventa:invoke:electron:windows:tray:close",
        ["get-pin-state"] = "eventa:invoke:electron:windows:tray:get-pin-state",
        ["toggle-pin"] = "eventa:invoke:electron:windows:tray:toggle-pin",
        ["set-collapsed"] = "eventa:invoke:electron:windows:tray:set-collapsed",
    };

    /// <summary>
    /// Registers the popover invoke payloads. The coordinator calls this
    /// inside the <c>KirieEventaJsonRegistry</c> chain in
    /// <c>Main._Ready</c>; it needs no existing contracts file changed.
    /// </summary>
    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                ClosePopover,
                TrayCompanionShellJsonContext.Default.EmptyPayload,
                TrayCompanionShellJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                GetPinState,
                TrayCompanionShellJsonContext.Default.Boolean,
                TrayCompanionShellJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                TogglePin,
                TrayCompanionShellJsonContext.Default.Boolean,
                TrayCompanionShellJsonContext.Default.Boolean)
            .RegisterInvoke(
                SetCollapsed,
                TrayCompanionShellJsonContext.Default.EmptyPayload,
                TrayCompanionShellJsonContext.Default.TrayPopoverCollapsedPayload);
    }

    /// <summary>
    /// Answers the popover channels from a coordinator the popover manager
    /// owns. <paramref name="closeWindow"/> hides the managed window,
    /// mirroring the Electron close handler; pin and collapse only flip the
    /// coordinator, which the manager reads for blur-hide.
    /// </summary>
    public static IDisposable Attach(
        IEventContext context,
        TrayCompanionShellCoordinator coordinator,
        Action closeWindow)
    {
        return new DisposableGroup(
            context.RegisterInvokeHandler(
                ClosePopover,
                (EmptyPayload _, CancellationToken _) =>
                {
                    closeWindow();
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                GetPinState,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(coordinator.Pinned)),
            context.RegisterInvokeHandler(
                TogglePin,
                (bool pinned, CancellationToken _) => Task.FromResult(coordinator.TogglePin(pinned))),
            context.RegisterInvokeHandler(
                SetCollapsed,
                (TrayPopoverCollapsedPayload payload, CancellationToken _) =>
                {
                    coordinator.SetCollapsed(payload.Collapsed);
                    return Task.FromResult(new EmptyPayload());
                }));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TrayPopoverCollapsedPayload))]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(bool))]
internal sealed partial class TrayCompanionShellJsonContext : JsonSerializerContext;
