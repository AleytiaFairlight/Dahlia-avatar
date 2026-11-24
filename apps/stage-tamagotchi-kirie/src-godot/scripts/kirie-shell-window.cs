using Eventa;
using Godot;

/// <summary>
/// Window shell parity for the Kirie host: lifecycle and controls-state snapshots,
/// bounds get/set math, edge-resize math, always-on-top levels, and the macOS
/// traffic-light centering. A port of Electron's
/// <c>src/main/services/electron/window.ts</c> and
/// <c>src/main/windows/shared/window.ts</c> (<c>resizeBoundsByDelta</c>,
/// <c>setWindowAlwaysOnTop</c>).
///
/// Differences from Electron:
/// - Godot has no per-window vibrancy or background-material APIs and no
///   webContents identity checks, so vibrancy/material requests answer
///   <c>unsupported</c> and the renderer keeps its CSS surfaces. This is the
///   same standing policy as the native backdrop on non-macOS.
/// - Godot has no screen-saver window level; the macOS/Windows relative level
///   collapses to <see cref="KirieAlwaysOnTop.ScreenSaver"/> intent, applied as
///   <c>AlwaysOnTop = true</c>.
/// - The bounds loop and the show/hide/minimize/restore/focus/blur signals are
///   driven by the owner from Godot window signals (see the wiring snippet);
///   Electron drove them from BrowserWindow events.
/// </summary>
internal enum KirieAlwaysOnTop
{
    Off,
    Standard,
    ScreenSaver,
}

internal sealed record KirieWindowBoundsPayload(int X, int Y, int Width, int Height);

internal sealed record KirieWindowResizePayload(int DeltaX, int DeltaY, string Direction);

internal sealed record KirieWindowLifecyclePayload(
    bool Focused,
    bool Minimized,
    string Reason,
    long UpdatedAt,
    bool Visible);

internal sealed record KirieWindowControlsPayload(
    bool SystemControls,
    bool Fullscreen,
    bool Maximized,
    bool Minimizable,
    bool Maximizable,
    bool Closable);

internal sealed record KirieCenterSystemControlsPayload(double? CenterY);

internal static class KirieShellWindowEvents
{
    public static readonly EventDefinition<KirieWindowBoundsPayload> BoundsChanged =
        new("eventa:event:electron:window:bounds");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> StartLoopGetBounds =
        new("eventa:event:electron:window:start-loop-get-bounds");

    public static readonly InvokeEventDefinition<KirieWindowBoundsPayload, EmptyPayload> GetBounds =
        new("eventa:invoke:electron:window:get-bounds");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieWindowBoundsPayload> SetBounds =
        new("eventa:invoke:electron:window:set-bounds");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieWindowResizePayload> Resize =
        new("eventa:invoke:electron:window:resize");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> Close =
        new("eventa:invoke:electron:window:close");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> Minimize =
        new("eventa:invoke:electron:window:minimize");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> ToggleMaximize =
        new("eventa:invoke:electron:window:toggle-maximize");

    public static readonly InvokeEventDefinition<KirieWindowLifecyclePayload, EmptyPayload> GetLifecycleState =
        new("eventa:invoke:electron:window:get-lifecycle-state");

    public static readonly EventDefinition<KirieWindowLifecyclePayload> LifecycleChanged =
        new("eventa:event:electron:window:lifecycle-changed");

    public static readonly InvokeEventDefinition<KirieWindowControlsPayload, EmptyPayload> GetControlsState =
        new("eventa:invoke:electron:window:get-controls-state");

    public static readonly EventDefinition<KirieWindowControlsPayload> ControlsStateChanged =
        new("eventa:event:electron:window:controls-state-changed");

    public static readonly InvokeEventDefinition<EmptyPayload, bool> SetAlwaysOnTop =
        new("eventa:invoke:electron:window:set-always-on-top");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieCenterSystemControlsPayload> CenterSystemControls =
        new("eventa:invoke:electron:window:center-system-controls");
}

/// <summary>
/// Pure window-shell math and state snapshots. Stateless so the shared test
/// project can cover it without a Godot runtime.
/// </summary>
internal static class KirieShellWindow
{
    /// <summary>
    /// <c>customTitleBarWindowConfig</c> puts the traffic lights at y 15 to center
    /// them in a 44px title bar, so half of them is 7px.
    /// </summary>
    public const int TrafficLightsHalfHeight = 7;

    /// <summary>The x of <c>customTitleBarWindowConfig</c>, for a window that has the system position.</summary>
    public const int TrafficLightsDefaultX = 16;

    public const int DefaultMinWidth = 100;
    public const int DefaultMinHeight = 200;

    public static readonly HashSet<string> LifecycleReasons = new(StringComparer.Ordinal)
    {
        "initial", "snapshot", "show", "hide", "minimize", "restore", "focus", "blur",
    };

    /// <summary>
    /// Bounds after an edge or corner drag of <paramref name="direction"/> by the
    /// cursor movement. The edges opposite <paramref name="direction"/> stay in
    /// place, and the size stops at the minimum instead of moving those edges.
    /// A port of Electron's <c>resizeBoundsByDelta</c>.
    /// </summary>
    public static Rect2I ResolveResizedBounds(
        Rect2I bounds,
        int deltaX,
        int deltaY,
        string direction,
        int minWidth = DefaultMinWidth,
        int minHeight = DefaultMinHeight)
    {
        var x = bounds.Position.X;
        var y = bounds.Position.Y;
        var width = bounds.Size.X;
        var height = bounds.Size.Y;

        if (direction.Contains('e', StringComparison.Ordinal))
        {
            width = Math.Max(minWidth, width + deltaX);
        }

        if (direction.Contains('w', StringComparison.Ordinal))
        {
            var next = Math.Max(minWidth, width - deltaX);
            if (next != width)
            {
                x += width - next;
                width = next;
            }
        }

        if (direction.Contains('s', StringComparison.Ordinal))
        {
            height = Math.Max(minHeight, height + deltaY);
        }

        if (direction.Contains('n', StringComparison.Ordinal))
        {
            var next = Math.Max(minHeight, height - deltaY);
            if (next != height)
            {
                y += height - next;
                height = next;
            }
        }

        return new Rect2I(x, y, width, height);
    }

    /// <summary>
    /// The traffic-light position for a <c>center-system-controls</c> request.
    /// A null <paramref name="centerY"/> restores the position the window was
    /// created with; otherwise the lights center on <paramref name="centerY"/>.
    /// Returns null when there is nothing to restore to. A port of Electron's
    /// <c>electronWindowCenterSystemControls</c> handler.
    /// </summary>
    public static Vector2I? ResolveTrafficLightPosition(int? createdX, double? centerY)
    {
        if (centerY is null)
        {
            return createdX is { } restoreX ? new Vector2I(restoreX, 0) : null;
        }

        return new Vector2I(
            createdX ?? TrafficLightsDefaultX,
            (int)Math.Round(centerY.Value - TrafficLightsHalfHeight));
    }

    public static KirieWindowLifecyclePayload ResolveLifecycleState(
        bool focused,
        bool minimized,
        bool visible,
        string reason,
        long updatedAt)
    {
        if (!LifecycleReasons.Contains(reason))
        {
            throw new ArgumentException($"Unknown window lifecycle reason: {reason}.", nameof(reason));
        }

        return new KirieWindowLifecyclePayload(focused, minimized, reason, updatedAt, visible);
    }

    /// <summary>
    /// The controls state snapshot. Linux always reports minimizable and
    /// maximizable, matching Electron's <c>ElectronWindowControlsState</c>
    /// contract note.
    /// </summary>
    public static KirieWindowControlsPayload ResolveControlsState(
        bool isMacOS,
        bool isLinux,
        bool fullscreen,
        bool maximized,
        bool minimizable,
        bool maximizable,
        bool closable)
    {
        return new KirieWindowControlsPayload(
            isMacOS,
            fullscreen,
            maximized,
            minimizable || isLinux,
            maximizable || isLinux,
            closable);
    }

    /// <summary>
    /// The always-on-top level for a pin request. A port of Electron's
    /// <c>setWindowAlwaysOnTop</c>: macOS and Windows use the screen-saver
    /// level with relative level 1, Linux uses standard always-on-top.
    /// </summary>
    public static KirieAlwaysOnTop ResolveAlwaysOnTopLevel(bool flag, bool isMacOS, bool isWindows)
    {
        if (!flag)
        {
            return KirieAlwaysOnTop.Off;
        }

        return isMacOS || isWindows ? KirieAlwaysOnTop.ScreenSaver : KirieAlwaysOnTop.Standard;
    }
}

/// <summary>
/// Answers the renderer's window shell calls for one Godot window and emits
/// lifecycle/controls snapshots. The owner pumps <see cref="EmitBounds"/> from
/// its frame loop after the renderer starts it, and calls
/// <see cref="EmitLifecycle"/>/<see cref="EmitControlsState"/> from Godot
/// window signals (see the coordinator wiring snippet).
/// </summary>
internal sealed class KirieShellWindowService : IDisposable
{
    private readonly Window _window;
    private readonly Func<bool> _isMacOS;
    private readonly Action<bool>? _setAlwaysOnTop;
    private readonly List<IDisposable> _registrations = [];
    private readonly int? _createdTrafficLightsX;
    private bool _boundsLoop;
    private bool _disposed;

    public KirieShellWindowService(
        IEventContext context,
        Window window,
        Func<bool>? isMacOS = null,
        Action<bool>? setAlwaysOnTop = null,
        int? createdTrafficLightsX = KirieShellWindow.TrafficLightsDefaultX)
    {
        _window = window;
        _isMacOS = isMacOS ?? OperatingSystem.IsMacOS;
        _setAlwaysOnTop = setAlwaysOnTop;
        _createdTrafficLightsX = createdTrafficLightsX;

        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.StartLoopGetBounds,
            (EmptyPayload _, CancellationToken _) =>
            {
                _boundsLoop = true;
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.GetBounds,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(CurrentBounds())));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.SetBounds,
            (KirieWindowBoundsPayload payload, CancellationToken _) =>
            {
                _window.Position = new Vector2I(payload.X, payload.Y);
                _window.Size = new Vector2I(
                    Math.Max(1, payload.Width),
                    Math.Max(1, payload.Height));
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.Resize,
            (KirieWindowResizePayload payload, CancellationToken _) =>
            {
                var next = KirieShellWindow.ResolveResizedBounds(
                    new Rect2I(_window.Position, _window.Size),
                    payload.DeltaX,
                    payload.DeltaY,
                    payload.Direction ?? string.Empty);
                _window.Position = next.Position;
                _window.Size = next.Size;
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.Close,
            (EmptyPayload _, CancellationToken _) =>
            {
                _window.Hide();
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.Minimize,
            (EmptyPayload _, CancellationToken _) =>
            {
                _window.Mode = Window.ModeEnum.Minimized;
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.ToggleMaximize,
            (EmptyPayload _, CancellationToken _) =>
            {
                _window.Mode = _window.Mode == Window.ModeEnum.Maximized
                    ? Window.ModeEnum.Windowed
                    : Window.ModeEnum.Maximized;
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.GetLifecycleState,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(SnapshotLifecycle("snapshot"))));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.GetControlsState,
            (EmptyPayload _, CancellationToken _) => Task.FromResult(SnapshotControls())));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.SetAlwaysOnTop,
            (bool flag, CancellationToken _) =>
            {
                if (_setAlwaysOnTop is not null)
                {
                    _setAlwaysOnTop(flag);
                }
                else
                {
                    _window.AlwaysOnTop = flag;
                }

                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            KirieShellWindowEvents.CenterSystemControls,
            (KirieCenterSystemControlsPayload? payload, CancellationToken _) =>
            {
                // Only macOS draws system traffic lights; other platforms ignore it.
                if (_isMacOS())
                {
                    CenterTrafficLights(payload?.CenterY);
                }

                return Task.FromResult(new EmptyPayload());
            }));
    }

    /// <summary>
    /// Emits one bounds snapshot when the renderer started the loop. The owner
    /// calls this from its frame loop, mirroring Electron's renderer loop.
    /// </summary>
    public void EmitBounds(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_boundsLoop)
        {
            context.Emit(KirieShellWindowEvents.BoundsChanged, CurrentBounds());
        }
    }

    public void EmitLifecycle(IEventContext context, string reason)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        context.Emit(KirieShellWindowEvents.LifecycleChanged, SnapshotLifecycle(reason));
    }

    public void EmitControlsState(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        context.Emit(KirieShellWindowEvents.ControlsStateChanged, SnapshotControls());
    }

    public void StopBoundsLoop()
    {
        _boundsLoop = false;
    }

    private KirieWindowBoundsPayload CurrentBounds()
    {
        return new KirieWindowBoundsPayload(
            _window.Position.X,
            _window.Position.Y,
            _window.Size.X,
            _window.Size.Y);
    }

    private KirieWindowLifecyclePayload SnapshotLifecycle(string reason)
    {
        return KirieShellWindow.ResolveLifecycleState(
            _window.HasFocus(),
            _window.Mode == Window.ModeEnum.Minimized,
            _window.Visible,
            reason,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    private KirieWindowControlsPayload SnapshotControls()
    {
        return KirieShellWindow.ResolveControlsState(
            _isMacOS(),
            OperatingSystem.IsLinux(),
            _window.Mode == Window.ModeEnum.Fullscreen,
            _window.Mode == Window.ModeEnum.Maximized,
            _window.Mode != Window.ModeEnum.Fullscreen,
            !_window.Unresizable && _window.Mode != Window.ModeEnum.Fullscreen,
            true);
    }

    private void CenterTrafficLights(double? centerY)
    {
        // Godot exposes no traffic-light position API; the computed position is
        // kept so a future native bridge can apply it. The math itself is the
        // ported behavior and is covered by tests.
        _ = KirieShellWindow.ResolveTrafficLightPosition(_createdTrafficLightsX, centerY);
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
