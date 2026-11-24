using Eventa;
using Godot;

/// <summary>
/// Screen parity for the Kirie host: display enumeration, DIP/point
/// conversions, and the change-only cursor loop. A port of Electron's
/// <c>src/main/services/electron/screen.ts</c>.
///
/// Differences from Electron:
/// - Electron converts with the window's display scale factor per call
///   (<c>dipToScreenRect(window, rect)</c>). Godot exposes one scale per
///   screen, so conversions take an explicit scale, resolved from
///   <see cref="DesktopWindowSizing.GetDisplayScale"/> by the caller.
/// - The cursor loop is pumped by the owner (per frame or on a timer) instead
///   of Electron's renderer loop; unchanged positions send nothing, matching
///   the <c>sent</c> dedup in <c>createScreenService</c>.
/// </summary>
internal sealed record KirieScreenRect(int X, int Y, int Width, int Height);

internal sealed record KirieScreenPoint(int X, int Y);

internal sealed record KirieDisplayPayload(
    int Id,
    KirieScreenRect Bounds,
    KirieScreenRect WorkArea,
    float ScaleFactor,
    bool IsPrimary);

internal static class KirieScreenEvents
{
    public static readonly EventDefinition<KirieScreenPoint> CursorScreenPoint =
        new("eventa:event:electron:screen:cursor-screen-point");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> StartLoopGetCursorScreenPoint =
        new("eventa:event:electron:screen:start-loop-get-cursor-screen-point");

    public static readonly InvokeEventDefinition<KirieDisplayPayload[], EmptyPayload> GetAllDisplays =
        new("eventa:invoke:electron:screen:get-all-displays");

    public static readonly InvokeEventDefinition<KirieDisplayPayload, EmptyPayload> GetPrimaryDisplay =
        new("eventa:invoke:electron:screen:get-primary-display");

    public static readonly InvokeEventDefinition<KirieScreenPoint, EmptyPayload> GetCursorScreenPoint =
        new("eventa:invoke:electron:screen:get-cursor-screen-point");

    public static readonly InvokeEventDefinition<KirieScreenPoint, KirieScreenPoint?> DipToScreenPoint =
        new("eventa:invoke:electron:screen:dip-to-screen-point");

    public static readonly InvokeEventDefinition<KirieScreenRect, KirieScreenRect?> DipToScreenRect =
        new("eventa:invoke:electron:screen:dip-to-screen-rect");

    public static readonly InvokeEventDefinition<KirieScreenPoint, KirieScreenPoint?> ScreenToDipPoint =
        new("eventa:invoke:electron:screen:screen-to-dip-point");

    public static readonly InvokeEventDefinition<KirieScreenRect, KirieScreenRect?> ScreenToDipRect =
        new("eventa:invoke:electron:screen:screen-to-dip-rect");
}

/// <summary>
/// Pure screen math. Stateless so the shared test project can cover it
/// without a Godot runtime.
/// </summary>
internal static class KirieScreenMapping
{
    /// <summary>
    /// Whether the cursor position must be sent: the first poll after a loop
    /// start always sends, afterwards only a moved cursor sends. A port of the
    /// <c>sent</c> dedup in <c>createScreenService</c>.
    /// </summary>
    public static bool ShouldEmitCursorPoint(KirieScreenPoint? lastSent, KirieScreenPoint current)
    {
        return lastSent is null
            || lastSent.X != current.X
            || lastSent.Y != current.Y;
    }

    public static KirieScreenPoint DipToScreenPoint(KirieScreenPoint dip, float scale)
    {
        return new KirieScreenPoint(
            Mathf.RoundToInt(dip.X * scale),
            Mathf.RoundToInt(dip.Y * scale));
    }

    public static KirieScreenPoint ScreenToDipPoint(KirieScreenPoint screen, float scale)
    {
        if (scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), "The display scale must be positive.");
        }

        return new KirieScreenPoint(
            Mathf.RoundToInt(screen.X / scale),
            Mathf.RoundToInt(screen.Y / scale));
    }

    public static KirieScreenRect DipToScreenRect(KirieScreenRect dip, float scale)
    {
        var origin = DipToScreenPoint(new KirieScreenPoint(dip.X, dip.Y), scale);
        return new KirieScreenRect(
            origin.X,
            origin.Y,
            Mathf.RoundToInt(dip.Width * scale),
            Mathf.RoundToInt(dip.Height * scale));
    }

    public static KirieScreenRect ScreenToDipRect(KirieScreenRect screen, float scale)
    {
        var origin = ScreenToDipPoint(new KirieScreenPoint(screen.X, screen.Y), scale);
        return new KirieScreenRect(
            origin.X,
            origin.Y,
            Mathf.RoundToInt(screen.Width / scale),
            Mathf.RoundToInt(screen.Height / scale));
    }

    public static KirieDisplayPayload ResolveDisplay(int screen, bool isPrimary)
    {
        var bounds = DisplayServer.ScreenGetSize(screen);
        var position = DisplayServer.ScreenGetPosition(screen);
        var workArea = DisplayServer.ScreenGetUsableRect(screen);
        return new KirieDisplayPayload(
            screen,
            new KirieScreenRect(position.X, position.Y, bounds.X, bounds.Y),
            new KirieScreenRect(workArea.Position.X, workArea.Position.Y, workArea.Size.X, workArea.Size.Y),
            DisplayServer.ScreenGetScale(screen),
            isPrimary);
    }
}

/// <summary>
/// Answers the renderer's display calls for one host window and emits the
/// cursor position while the loop runs. The owner pumps
/// <see cref="PollCursor"/> per frame or on a timer; a reloaded renderer
/// restarts the loop with no position so the next tick sends even an
/// unmoved cursor, matching Electron.
/// </summary>
internal sealed class KirieScreenService : IDisposable
{
    private readonly Window _window;
    private readonly List<IDisposable> _registrations = [];
    private KirieScreenPoint? _sent;
    private bool _loop;
    private bool _disposed;

    public KirieScreenService(IEventContext context, Window window)
    {
        _window = window;

        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.StartLoopGetCursorScreenPoint,
            (EmptyPayload _, CancellationToken _) =>
            {
                _sent = null;
                _loop = true;
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.GetAllDisplays,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(AllDisplays())));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.GetPrimaryDisplay,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(PrimaryDisplay())));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.GetCursorScreenPoint,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(CursorPoint())));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.DipToScreenPoint,
            (KirieScreenPoint? point, CancellationToken _) => Task.FromResult(
                point is null ? CursorPoint() : ConvertDipPoint(point, toScreen: true))));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.DipToScreenRect,
            (KirieScreenRect? rect, CancellationToken _) => Task.FromResult(
                rect is null ? CurrentBounds() : ConvertDipRect(rect, toScreen: true))));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.ScreenToDipPoint,
            (KirieScreenPoint? point, CancellationToken _) => Task.FromResult(
                point is null ? CursorPoint() : ConvertDipPoint(point, toScreen: false))));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieScreenEvents.ScreenToDipRect,
            (KirieScreenRect? rect, CancellationToken _) => Task.FromResult(
                rect is null ? CurrentBounds() : ConvertDipRect(rect, toScreen: false))));
    }

    /// <summary>
    /// Emits the cursor position when it moved since the last emission. The
    /// owner calls this while the loop runs, mirroring Electron's renderer
    /// loop tick.
    /// </summary>
    public void PollCursor(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_loop)
        {
            return;
        }

        var current = CursorPoint();
        if (!KirieScreenMapping.ShouldEmitCursorPoint(_sent, current))
        {
            return;
        }

        _sent = current;
        context.Emit(KirieScreenEvents.CursorScreenPoint, current);
    }

    public void StopLoop()
    {
        _loop = false;
    }

    private KirieScreenPoint CursorPoint()
    {
        var position = DisplayServer.MouseGetPosition();
        return new KirieScreenPoint(position.X, position.Y);
    }

    private KirieScreenRect CurrentBounds()
    {
        return new KirieScreenRect(
            _window.Position.X,
            _window.Position.Y,
            _window.Size.X,
            _window.Size.Y);
    }

    private float Scale()
    {
        return DesktopWindowSizing.GetDisplayScale(_window);
    }

    private KirieScreenPoint ConvertDipPoint(KirieScreenPoint point, bool toScreen)
    {
        return toScreen
            ? KirieScreenMapping.DipToScreenPoint(point, Scale())
            : KirieScreenMapping.ScreenToDipPoint(point, Scale());
    }

    private KirieScreenRect ConvertDipRect(KirieScreenRect rect, bool toScreen)
    {
        return toScreen
            ? KirieScreenMapping.DipToScreenRect(rect, Scale())
            : KirieScreenMapping.ScreenToDipRect(rect, Scale());
    }

    private static KirieDisplayPayload[] AllDisplays()
    {
        var primary = (int)DisplayServer.ScreenOfMainWindow;
        var displays = new KirieDisplayPayload[DisplayServer.GetScreenCount()];
        for (var screen = 0; screen < displays.Length; screen++)
        {
            displays[screen] = KirieScreenMapping.ResolveDisplay(screen, screen == primary);
        }

        return displays;
    }

    private static KirieDisplayPayload PrimaryDisplay()
    {
        var primary = (int)DisplayServer.ScreenOfMainWindow;
        if (primary == DisplayServer.InvalidScreen)
        {
            primary = 0;
        }

        return KirieScreenMapping.ResolveDisplay(primary, isPrimary: true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
    }
}
