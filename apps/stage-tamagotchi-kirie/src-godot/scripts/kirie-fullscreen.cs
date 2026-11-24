using System.Text.Json;
using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;

/// <summary>
/// Fullscreen-mode host state: the mode the user chose, the surface a host
/// reports, and the open request a workspace window consumes once.
/// Port of Electron's <c>windows/main/index.ts</c> fullscreen handlers and
/// <c>windows/workspace/index.ts</c> open-request plumbing
/// (<c>electronMainWindowEnterFullscreen</c>,
/// <c>electronMainWindowSetFullscreenBounds</c>,
/// <c>electronFullscreenSurfaceChanged</c>,
/// <c>electronMainWindowGetFullscreenState</c>,
/// <c>electronWorkspaceWindowGetOpenRequest</c>,
/// <c>electronFullscreenExit</c>, <c>electronFullscreenSetMode</c>,
/// <c>electronFullscreenPack</c>, <c>electronFullscreenRequestClose</c>).
/// Window geometry stays with the shell-window manager: this coordinator
/// owns only the protocol state, and reads/applies bounds through the
/// injected delegates, so it runs under the test harness with fakes.
/// </summary>
internal enum KirieFullscreenMode
{
    Off,
    SingleWindow,
    MultiWindow,
}

internal sealed record KirieWindowRectangle(int X, int Y, int Width, int Height);

internal sealed record KirieFullscreenGeometry(KirieWindowRectangle Bounds, KirieWindowRectangle WorkArea);

internal sealed record KirieFullscreenCarriedSurface(string Id, JsonElement? State);

internal sealed record KirieFullscreenPack(string Surface, List<KirieFullscreenCarriedSurface> Surfaces);

internal sealed record KirieFullscreenOpenRequest(string Surface, string? Route, KirieFullscreenPack? Pack);

internal sealed class KirieFullscreenCoordinator
{
    private readonly Func<KirieFullscreenGeometry> _getGeometry;
    private readonly Action<KirieWindowRectangle> _setBounds;
    private KirieWindowRectangle? _home;
    private string? _surface;
    private List<string> _mounted = [];
    private KirieFullscreenOpenRequest? _first;
    private string? _shown;

    public KirieFullscreenCoordinator(
        Func<KirieFullscreenGeometry> getGeometry,
        Action<KirieWindowRectangle> setBounds)
    {
        _getGeometry = getGeometry;
        _setBounds = setBounds;
    }

    public KirieFullscreenMode Mode { get; private set; } = KirieFullscreenMode.Off;

    public bool IsEntered => _home is not null;

    public string? Surface => _surface;

    public IReadOnlyList<string> Mounted => _mounted;

    /// <summary>
    /// Starts the fullscreen mode: remembers the bounds to restore, like
    /// Electron's <c>boundsBeforeFullscreen</c>. Returns the current bounds
    /// and work area so the page can plan the move.
    /// </summary>
    public KirieFullscreenGeometry Enter()
    {
        var geometry = _getGeometry();
        _home ??= geometry.Bounds;
        return geometry;
    }

    /// <summary>
    /// Sets the window bounds in fullscreen mode. The renderer animates the
    /// glide itself from the answered bounds; the host applies the target.
    /// </summary>
    public void RequestBounds(KirieWindowRectangle bounds)
    {
        if (!IsEntered)
        {
            throw new InvalidOperationException("The main window is not in fullscreen mode.");
        }

        _setBounds(bounds);
    }

    /// <summary>
    /// Reports what the page shows. A report while the mode is closed clears
    /// the surface, like Electron's <c>fullscreenSurface</c> assignment.
    /// </summary>
    public void ReportSurface(string? surface, IEnumerable<string> mounted)
    {
        if (!IsEntered)
        {
            _surface = null;
            _mounted = [];
            return;
        }

        _surface = surface;
        _mounted = [.. mounted];
    }

    public KirieFullscreenStatePayload? GetState()
    {
        if (_home is null)
        {
            return null;
        }

        var geometry = _getGeometry();
        return new KirieFullscreenStatePayload(_home, geometry.WorkArea, _surface);
    }

    public KirieWindowRectangle Exit()
    {
        if (_home is null)
        {
            throw new InvalidOperationException("The main window is not in fullscreen mode.");
        }

        var home = _home;
        _home = null;
        _surface = null;
        _mounted = [];
        return home;
    }

    public void SetMode(KirieFullscreenMode mode)
    {
        Mode = mode;
    }

    /// <summary>Remembers what the multi-window workspace window opened for.</summary>
    public void SetFirstOpen(KirieFullscreenOpenRequest request)
    {
        _first = request;
    }

    /// <summary>
    /// Answers the workspace page: the opening request once, then the shown
    /// surface after a reload. Mirrors the workspace window's
    /// <c>first ?? (shown ? { surface: shown } : undefined)</c>.
    /// </summary>
    public KirieFullscreenOpenRequest? TakeOpenRequest()
    {
        var request = _first ?? (_shown is not null ? new KirieFullscreenOpenRequest(_shown, null, null) : null);
        _first = null;
        return request;
    }

    /// <summary>Reports what the workspace page shows, with the same closed-mode rule as the main window.</summary>
    public void ReportShown(string? surface, IEnumerable<string> mounted)
    {
        _shown = surface;
        ReportSurface(surface, mounted);
    }

    public void ClearShown()
    {
        _shown = null;
        _mounted = [];
    }
}

internal sealed record KirieFullscreenEnterResultPayload(KirieWindowRectangle Bounds, KirieWindowRectangle WorkArea);

internal sealed record KirieFullscreenSetBoundsPayload(
    KirieWindowRectangle Bounds,
    int? Duration,
    int? Delay,
    List<double>? Curve);

internal sealed record KirieFullscreenSurfaceChangedPayload(string? Surface, List<string> Mounted);

internal sealed record KirieFullscreenStatePayload(KirieWindowRectangle Home, KirieWindowRectangle WorkArea, string? Surface);

internal sealed record KirieFullscreenExitPayload(string Reason);

internal sealed record KirieFullscreenSetModePayload(string Mode);

internal sealed record KirieFullscreenPackPayload(string Surface, List<KirieFullscreenCarriedSurface> Surfaces);

internal static class KirieFullscreenEvents
{
    public static readonly InvokeEventDefinition<KirieFullscreenEnterResultPayload, EmptyPayload> EnterFullscreen =
        new("eventa:invoke:electron:windows:main:fullscreen:enter");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieFullscreenSetBoundsPayload> SetFullscreenBounds =
        new("eventa:invoke:electron:windows:main:fullscreen:bounds");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieFullscreenSurfaceChangedPayload> SurfaceChanged =
        new("eventa:invoke:electron:fullscreen:surface-changed");

    public static readonly InvokeEventDefinition<KirieFullscreenStatePayload?, EmptyPayload> GetFullscreenState =
        new("eventa:invoke:electron:windows:main:fullscreen:state");

    public static readonly InvokeEventDefinition<KirieFullscreenOpenRequest?, EmptyPayload> WorkspaceGetOpenRequest =
        new("eventa:invoke:electron:windows:workspace:open-request");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieFullscreenExitPayload> FullscreenExit =
        new("eventa:invoke:electron:fullscreen:exit");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieFullscreenSetModePayload> SetMode =
        new("eventa:invoke:electron:fullscreen:mode");

    public static readonly EventDefinition<KirieFullscreenOpenRequest> FullscreenOpen =
        new("eventa:event:electron:fullscreen:open");

    public static readonly EventDefinition<EmptyPayload> FullscreenClose =
        new("eventa:event:electron:fullscreen:close");

    public static readonly InvokeEventDefinition<KirieFullscreenPackPayload?, EmptyPayload> FullscreenPack =
        new("eventa:invoke:electron:fullscreen:pack");

    public static readonly InvokeEventDefinition<bool, EmptyPayload> FullscreenRequestClose =
        new("eventa:invoke:electron:fullscreen:request-close");

    /// <summary>
    /// The Eventa ids, mirroring <c>src-web/src/shared/eventa/fullscreen.ts</c>.
    /// The C# and TypeScript tests assert these stay in sync.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EventIds = new Dictionary<string, string>
    {
        ["main-enter"] = "eventa:invoke:electron:windows:main:fullscreen:enter",
        ["main-bounds"] = "eventa:invoke:electron:windows:main:fullscreen:bounds",
        ["surface-changed"] = "eventa:invoke:electron:fullscreen:surface-changed",
        ["main-state"] = "eventa:invoke:electron:windows:main:fullscreen:state",
        ["workspace-open-request"] = "eventa:invoke:electron:windows:workspace:open-request",
        ["exit"] = "eventa:invoke:electron:fullscreen:exit",
        ["set-mode"] = "eventa:invoke:electron:fullscreen:mode",
        ["open"] = "eventa:event:electron:fullscreen:open",
        ["close"] = "eventa:event:electron:fullscreen:close",
        ["pack"] = "eventa:invoke:electron:fullscreen:pack",
        ["request-close"] = "eventa:invoke:electron:fullscreen:request-close",
    };

    /// <summary>
    /// Registers the fullscreen invoke payloads. The coordinator calls this
    /// inside the <c>KirieEventaJsonRegistry</c> chain in
    /// <c>Main._Ready</c>; it needs no existing contracts file changed.
    /// </summary>
    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                EnterFullscreen,
                KirieFullscreenJsonContext.Default.KirieFullscreenEnterResultPayload,
                KirieFullscreenJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                SetFullscreenBounds,
                KirieFullscreenJsonContext.Default.EmptyPayload,
                KirieFullscreenJsonContext.Default.KirieFullscreenSetBoundsPayload)
            .RegisterInvoke(
                SurfaceChanged,
                KirieFullscreenJsonContext.Default.EmptyPayload,
                KirieFullscreenJsonContext.Default.KirieFullscreenSurfaceChangedPayload)
            .RegisterInvoke(
                GetFullscreenState,
                KirieFullscreenJsonContext.Default.KirieFullscreenStatePayload,
                KirieFullscreenJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                WorkspaceGetOpenRequest,
                KirieFullscreenJsonContext.Default.KirieFullscreenOpenRequest,
                KirieFullscreenJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                FullscreenExit,
                KirieFullscreenJsonContext.Default.EmptyPayload,
                KirieFullscreenJsonContext.Default.KirieFullscreenExitPayload)
            .RegisterInvoke(
                SetMode,
                KirieFullscreenJsonContext.Default.EmptyPayload,
                KirieFullscreenJsonContext.Default.KirieFullscreenSetModePayload)
            .RegisterEvent(
                FullscreenOpen,
                KirieFullscreenJsonContext.Default.KirieFullscreenOpenRequest)
            .RegisterEvent(
                FullscreenClose,
                KirieFullscreenJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                FullscreenPack,
                KirieFullscreenJsonContext.Default.KirieFullscreenPackPayload,
                KirieFullscreenJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                FullscreenRequestClose,
                KirieFullscreenJsonContext.Default.Boolean,
                KirieFullscreenJsonContext.Default.EmptyPayload);
    }

    /// <summary>
    /// Answers the fullscreen channels from a coordinator the shell-window
    /// manager owns (it supplies the geometry delegates and emits the open
    /// and close events when it shows its hosts). Pack and request-close go
    /// to the shown host through <paramref name="requestFromHost"/>, which
    /// reports <c>(null, true)</c> while no host is shown, like a closed
    /// window in Electron.
    /// </summary>
    public static IDisposable Attach(
        IEventContext context,
        KirieFullscreenCoordinator coordinator,
        Func<(KirieFullscreenPackPayload? Pack, bool Closed)> requestFromHost)
    {
        return new DisposableGroup(
            context.RegisterInvokeHandler(
                EnterFullscreen,
                (EmptyPayload _, CancellationToken _) =>
                {
                    var geometry = coordinator.Enter();
                    return Task.FromResult(new KirieFullscreenEnterResultPayload(geometry.Bounds, geometry.WorkArea));
                }),
            context.RegisterInvokeHandler(
                SetFullscreenBounds,
                (KirieFullscreenSetBoundsPayload payload, CancellationToken _) =>
                {
                    coordinator.RequestBounds(payload.Bounds);
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                SurfaceChanged,
                (KirieFullscreenSurfaceChangedPayload payload, CancellationToken _) =>
                {
                    coordinator.ReportSurface(payload.Surface, payload.Mounted);
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                GetFullscreenState,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(coordinator.GetState())),
            context.RegisterInvokeHandler(
                WorkspaceGetOpenRequest,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(coordinator.TakeOpenRequest())),
            context.RegisterInvokeHandler(
                FullscreenExit,
                (KirieFullscreenExitPayload _, CancellationToken _) =>
                {
                    coordinator.Exit();
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                SetMode,
                (KirieFullscreenSetModePayload payload, CancellationToken _) =>
                {
                    coordinator.SetMode(ParseMode(payload.Mode));
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                FullscreenPack,
                (EmptyPayload _, CancellationToken _) =>
                {
                    var (pack, _) = requestFromHost();
                    return Task.FromResult(pack);
                }),
            context.RegisterInvokeHandler(
                FullscreenRequestClose,
                (EmptyPayload _, CancellationToken _) =>
                {
                    var (_, closed) = requestFromHost();
                    return Task.FromResult(closed);
                }));
    }

    internal static KirieFullscreenMode ParseMode(string mode)
    {
        return mode switch
        {
            "single-window" => KirieFullscreenMode.SingleWindow,
            "multi-window" => KirieFullscreenMode.MultiWindow,
            _ => KirieFullscreenMode.Off,
        };
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(KirieWindowRectangle))]
[JsonSerializable(typeof(KirieFullscreenGeometry))]
[JsonSerializable(typeof(KirieFullscreenCarriedSurface))]
[JsonSerializable(typeof(KirieFullscreenPack))]
[JsonSerializable(typeof(KirieFullscreenOpenRequest))]
[JsonSerializable(typeof(KirieFullscreenEnterResultPayload))]
[JsonSerializable(typeof(KirieFullscreenSetBoundsPayload))]
[JsonSerializable(typeof(KirieFullscreenSurfaceChangedPayload))]
[JsonSerializable(typeof(KirieFullscreenStatePayload))]
[JsonSerializable(typeof(KirieFullscreenExitPayload))]
[JsonSerializable(typeof(KirieFullscreenSetModePayload))]
[JsonSerializable(typeof(KirieFullscreenPackPayload))]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(bool))]
internal sealed partial class KirieFullscreenJsonContext : JsonSerializerContext;
