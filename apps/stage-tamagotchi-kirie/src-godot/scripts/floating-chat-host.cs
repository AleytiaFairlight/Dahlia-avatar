using Eventa;
using GdKirie.EventaAdapter;
using Godot;

/// <summary>
/// Owns the floating chat window: its placement beside the main window, the fold that the chat
/// button drives, and the keyboard move and resize. It matches
/// `apps/stage-tamagotchi/src/main/windows/chat/floating.ts`.
///
/// State model:
/// - `_folded` is the chat button state. It starts `true`, because no chat shows yet. The renderer
///   animates a fold first. The window hides when the renderer reports the content hidden.
/// - `_attachedOffset` is where the user attached the chat, from the main window. It changes only
///   when the user moves or resizes the chat. `_offset` is where an attached chat is now; it leaves
///   `_attachedOffset` when the work area has no room there, and comes back once there is room.
/// - `_move` is the drag by the grip. During it, the magnet attaches the chat, resists the hand,
///   and tears off. A glide back after a tear or a release is placed directly: the host runs no
///   animation clock of its own, so the chat steps to its place instead of gliding over 110 ms.
/// - The window is created on the first open and freed on a switch to the legacy mode.
/// - On macOS, an attached chat is a child window of the main window, so the window server moves
///   it with the main window during a drag.
///
/// The main window has no move or resize signal, so <see cref="Process"/> compares its rectangle on
/// each frame. All handlers and frame updates run on the Godot main thread.
/// </summary>
internal sealed class FloatingChatHost : IDisposable
{
    private const string WindowScenePath = "res://src-godot/floating-chat-window.tscn";

    private const ulong PersistDelayMilliseconds = 300;

    /// <summary>How long the main window must rest before a free chat near it attaches, in milliseconds.</summary>
    private const ulong AttachRestMilliseconds = 150;

    /// <summary>
    /// The longest wait, in milliseconds, for the renderer to report a fold as done. The fold
    /// animation takes 380 ms. A renderer that cannot animate never reports, and the window would
    /// stay on screen.
    /// </summary>
    private const ulong SettleTimeoutMilliseconds = 1000;

    /// <summary>
    /// The smallest floating chat that still shows the composer above one short bubble, with the
    /// character rail beside the panel, in logical pixels.
    /// </summary>
    private static readonly Vector2I MinimumLogicalSize = new(440, 360);

    /// <summary>A work area without edges, for a place that no edge of the screen limits.</summary>
    private static readonly MagnetRect Everywhere = new(-1_000_000, -1_000_000, 2_000_000, 2_000_000);

    // NOTICE:
    // The window server drags the main window by itself. During a drag, the attached chat that
    // Process places moved about 9 times a second, while the main window moved at the display
    // rate. A child window moves with its parent inside the window server.
    // Only macOS moves a child window with its parent, so only macOS links the chat.
    // Source: `attachToMain` in apps/stage-tamagotchi/src/main/windows/chat/floating.ts, and a
    // CGWindowList recording of a drag in Kirie on 2026-10-27.
    // Removal: when Godot reports the main window position on each frame of a native drag.
    private static readonly bool LinksToMain = OperatingSystem.IsMacOS();

    private readonly Node _owner;
    private readonly Window _mainWindow;
    private readonly KirieEventaJsonRegistry _registry;
    private readonly string _rendererUrl;
    private readonly MicrophonePermissionService _microphonePermissions;
    private readonly ChatWindowPreferences _preferences;
    private readonly Func<IEventContext, IDisposable> _attachChat;
    private readonly Action _onFoldedChanged;
    private readonly Action<ChatMagnetStatePayload?>? _onMagnetChanged;
    private FloatingChatWindow? _window;
    private bool _ready;
    private bool _folded = true;
    private string _side = "left";
    private string[] _resizeEdges = FloatingChatPlacement.AllResizeEdges;
    private Vector2I? _attachedOffset;
    private Vector2I? _offset;
    private Vector2I _freePosition;
    private ChatMove? _move;
    private bool _attaching;
    private bool _magnetShown;
    private Rect2I _restMainRect;
    private ulong _mainChangedAt;
    private bool _attachAttempted;

    /// <summary>
    /// The size the chat is meant to have, in native pixels. Only a resize changes it.
    /// </summary>
    private Vector2I _size;

    private Rect2I _lastMainRect;
    private bool _lastMainVisible;
    private bool _lastMainPinned;
    private Vector2I _lastPosition;
    private ulong? _settleDeadline;
    private ulong? _persistAt;
    private bool _disposed;

    public FloatingChatHost(
        Node owner,
        Window mainWindow,
        KirieEventaJsonRegistry registry,
        string rendererUrl,
        MicrophonePermissionService microphonePermissions,
        ChatWindowPreferences preferences,
        Func<IEventContext, IDisposable> attachChat,
        Action onFoldedChanged,
        Action<ChatMagnetStatePayload?>? onMagnetChanged = null)
    {
        _owner = owner;
        _mainWindow = mainWindow;
        _registry = registry;
        _rendererUrl = rendererUrl;
        _microphonePermissions = microphonePermissions;
        _preferences = preferences;
        _attachChat = attachChat;
        _onFoldedChanged = onFoldedChanged;
        _onMagnetChanged = onMagnetChanged;
    }

    /// <summary>Whether the chat is unfolded. The chat button shows this as pressed.</summary>
    public bool IsUnfolded => !_folded;

    /// <summary>Whether the floating chat window exists, shown or folded.</summary>
    public bool IsOpen => _window is not null;

    /// <summary>The context of the mounted chat page, or `null` before it mounts.</summary>
    public IEventContext? RendererContext =>
        _window is { } window && _ready ? window.Context : null;

    private bool IsAttached =>
        _preferences.Current.Placement == ChatWindowPreferences.AttachedPlacement;

    /// <summary>Shows the chat unfolded and focused. It creates the window when needed.</summary>
    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var window = _window ?? CreateWindow();
        SetFolded(false);
        EmitState();
        if (_ready)
        {
            window.ShowChat(focus: true);
        }
    }

    /// <summary>Folds a shown chat, or opens a folded one. The chat button calls this.</summary>
    public void Toggle()
    {
        if (_window is { } window && !_folded)
        {
            Fold(window);
            return;
        }

        Open();
    }

    /// <summary>Frees the window. A switch to the legacy mode calls this.</summary>
    public void Close()
    {
        if (_window is not { } window)
        {
            return;
        }

        PersistNow();
        Detach(window);
        window.Hide();
        window.QueueFree();
    }

    /// <summary>Moves the window into the saved placement.</summary>
    public void ApplyPlacement()
    {
        if (_window is { } window)
        {
            ApplyPlacementTo(window);
        }
    }

    /// <summary>
    /// Applies the saved pin and message feed without moving the window. An attached chat keeps the
    /// pin of the main window.
    /// </summary>
    public void ApplyPreferences()
    {
        if (_window is not { } window)
        {
            return;
        }

        if (!IsAttached)
        {
            window.AlwaysOnTop = _preferences.Current.Pinned;
        }

        EmitState();
    }

    /// <summary>
    /// Follows the main window, attaches a free chat the main window came near once it rests, and
    /// saves a moved or resized chat.
    /// </summary>
    public void Process()
    {
        if (_window is not { } window)
        {
            return;
        }

        var now = Time.GetTicksMsec();
        if (_settleDeadline is { } deadline && deadline <= now)
        {
            _settleDeadline = null;
            OnContentHidden(window);
        }

        // A resize from the native edges changes the size outside this host.
        if (window.Size != _size)
        {
            _size = window.Size;
            if (IsAttached)
            {
                Settle(window);
            }

            SchedulePersist(now);
        }

        if (IsAttached)
        {
            FollowMain(window, now);
        }
        else
        {
            TrackMainRest(window, now);
        }

        if (window.Position != _lastPosition)
        {
            _lastPosition = window.Position;
            if (!IsAttached && _move is null)
            {
                _freePosition = window.Position;
                SchedulePersist(now);
            }
        }

        if (_persistAt is { } persistAt && persistAt <= now)
        {
            PersistNow();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
    }

    private FloatingChatWindow CreateWindow()
    {
        var scene = ResourceLoader.Load<PackedScene>(WindowScenePath)
            ?? throw new InvalidOperationException(
                $"The floating chat window scene is missing: {WindowScenePath}");
        var window = scene.Instantiate<FloatingChatWindow>();
        _window = window;
        try
        {
            window.TreeExiting += () => OnWindowExiting(window);
            window.CloseRequested += () => Fold(window);
            window.RendererReady += () => OnRendererReady(window);
            _owner.AddChild(window);
            window.CurrentScreen = _mainWindow.CurrentScreen;
            DesktopWindowSizing.ApplyInitialDisplayScale(window);
            var scale = DesktopWindowSizing.GetDisplayScale(window);
            var saved = _preferences.Current.Floating;
            window.MinSize = ToNative(MinimumLogicalSize, scale);
            window.Size = new Vector2I(
                Math.Max(window.MinSize.X, Mathf.RoundToInt(saved.Width * scale)),
                Math.Max(window.MinSize.Y, Mathf.RoundToInt(saved.Height * scale)));
            _size = window.Size;
            _attachedOffset = saved.AttachedOffset;
            _offset = null;

            // The saved position can be on a display that is gone or smaller now.
            if (!IsAttached && saved.Position is { } position)
            {
                var kept = FloatingChatPlacement.KeepOnDisplay(
                    new Rect2I(position, _size),
                    Displays());
                _size = kept.Size;
                window.Size = kept.Size;
                window.Position = kept.Position;
            }
            else
            {
                DesktopWindowSizing.MoveToUsableCenter(window);
            }

            _freePosition = window.Position;
            // The main window can have another size than when the place was saved.
            if (_attachedOffset is { } attachedOffset)
            {
                var main = MainRect();
                AttachAt(main, main.Position + attachedOffset);
            }

            window.Initialize(_registry, _rendererUrl, _microphonePermissions, Attach);
            ApplyPlacementTo(window);
            _lastPosition = window.Position;
            _freePosition = window.Position;
        }
        catch
        {
            Detach(window);
            window.QueueFree();
            throw;
        }

        return window;
    }

    private IDisposable Attach(IEventContext context)
    {
        IDisposable[] registrations =
        [
            _attachChat(context),
            context.RegisterInvokeHandler(
                ChatWindowContracts.GetFloatingState,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(CurrentState())),
            context.RegisterInvokeHandler(
                ChatWindowContracts.FloatingContentHidden,
                (EmptyPayload _, CancellationToken _) => Complete(OnContentHidden)),
            context.RegisterInvokeHandler(
                ChatWindowContracts.FloatingFold,
                (EmptyPayload _, CancellationToken _) => Complete(Fold)),
            context.RegisterInvokeHandler(
                ChatWindowContracts.FloatingMoveBy,
                (ChatFloatingMoveByPayload payload, CancellationToken _) =>
                    Complete(window => MoveBy(window, payload))),
            context.RegisterInvokeHandler(
                ChatWindowContracts.FloatingMoveTo,
                (ChatFloatingMoveToPayload payload, CancellationToken _) =>
                    Complete(window => MoveTo(window, payload))),
            context.RegisterInvokeHandler(
                ChatWindowContracts.FloatingMoveEnd,
                (EmptyPayload _, CancellationToken _) => Complete(MoveEnd)),
            context.RegisterInvokeHandler(
                ChatWindowContracts.FloatingResizeBy,
                (ChatFloatingResizeByPayload payload, CancellationToken _) =>
                    Complete(window => ResizeBy(window, payload))),
        ];
        return new DisposableGroup(registrations);
    }

    private Task<EmptyPayload> Complete(Action<FloatingChatWindow> action)
    {
        if (_window is { } window)
        {
            action(window);
        }

        return Task.FromResult(new EmptyPayload());
    }

    private void OnRendererReady(FloatingChatWindow window)
    {
        if (window != _window)
        {
            return;
        }

        _ready = true;
        if (!_folded)
        {
            window.ShowChat(focus: true);
        }
    }

    private void OnWindowExiting(FloatingChatWindow window)
    {
        if (window == _window)
        {
            Detach(window);
        }
    }

    /// <summary>Forgets the window. A later open creates a new one, folded until then.</summary>
    private void Detach(FloatingChatWindow window)
    {
        if (window != _window)
        {
            return;
        }

        ClearMagnet();
        _window = null;
        _ready = false;
        _move = null;
        _attaching = false;
        _settleDeadline = null;
        _persistAt = null;
        SetFolded(true);
    }

    private ChatFloatingStatePayload CurrentState()
    {
        var settings = _preferences.Current;
        var attached = IsAttached;
        return new ChatFloatingStatePayload(
            settings.Placement,
            settings.Danmaku,
            _side,
            _resizeEdges,
            _folded,
            attached ? _mainWindow.AlwaysOnTop : (_window?.AlwaysOnTop ?? false));
    }

    private void EmitState()
    {
        // The renderer reads the first state when it mounts. Events go only to a mounted renderer.
        if (_window is { } window && _ready)
        {
            window.Context.Emit(ChatWindowContracts.FloatingStateChanged, CurrentState());
        }
    }

    private void SetFolded(bool value)
    {
        if (_folded == value)
        {
            return;
        }

        _folded = value;
        _onFoldedChanged();
    }

    private void Fold(FloatingChatWindow window)
    {
        SetFolded(true);
        // A renderer that is not mounted has no content to fold.
        if (!_ready || !window.Visible)
        {
            window.Hide();
            return;
        }

        _settleDeadline = Time.GetTicksMsec() + SettleTimeoutMilliseconds;
        EmitState();
    }

    private void OnContentHidden(FloatingChatWindow window)
    {
        _settleDeadline = null;
        // An unfold that overtook the animation leaves the window shown.
        if (_folded)
        {
            window.Hide();
        }
    }

    private void ApplyPlacementTo(FloatingChatWindow window)
    {
        if (IsAttached)
        {
            var main = MainRect();
            _attachedOffset ??= FloatingChatPlacement.DefaultAttachedOffset(main.Size, _size);
            _offset = RestingOffset(main);
            PlaceAt(window, main.Position + _offset.Value);
            LinkToMain(window);
            _lastMainRect = main;
            _lastMainVisible = _mainWindow.Visible;
            _lastMainPinned = _mainWindow.AlwaysOnTop;
            SettleSide(main, window.Position, attached: true);
        }
        else
        {
            window.Transient = false;
            window.AlwaysOnTop = _preferences.Current.Pinned;
            _freePosition = window.Position;
            SettleSide(MainRect(), window.Position, attached: false);
        }

        EmitState();
    }

    /// <summary>Saves whether the chat is attached. Only the magnet changes it.</summary>
    private void SavePlacement(string placement)
    {
        if (_preferences.Current.Placement != placement)
        {
            _preferences.Save(_preferences.Current with { Placement = placement });
        }
    }

    /// <summary>Links the chat to the main window while it is attached, and takes the pin of its placement.</summary>
    private void LinkPlacement(FloatingChatWindow window)
    {
        if (IsAttached)
        {
            LinkToMain(window);
            var main = MainRect();
            _lastMainRect = main;
            _lastMainVisible = _mainWindow.Visible;
            _lastMainPinned = _mainWindow.AlwaysOnTop;
        }
        else
        {
            window.Transient = false;
            window.AlwaysOnTop = _preferences.Current.Pinned;
        }

        EmitState();
    }

    /// <summary>
    /// Gives an attached chat the pin of the main window. On macOS the chat becomes a child window
    /// of the main window, which takes the level of its parent. Godot does not link a window that
    /// stays on top, so the chat drops its own pin first.
    /// </summary>
    private void LinkToMain(FloatingChatWindow window)
    {
        if (LinksToMain)
        {
            window.AlwaysOnTop = false;
            window.Transient = true;
            return;
        }

        window.AlwaysOnTop = _mainWindow.AlwaysOnTop;
    }

    /// <summary>
    /// Keeps an attached chat beside the main window, with its pin and its visibility.
    /// </summary>
    private void FollowMain(FloatingChatWindow window, ulong now)
    {
        var mainPinned = _mainWindow.AlwaysOnTop;
        if (mainPinned != _lastMainPinned)
        {
            _lastMainPinned = mainPinned;
            LinkToMain(window);
            EmitState();
        }

        var mainVisible = _mainWindow.Visible;
        if (mainVisible != _lastMainVisible)
        {
            _lastMainVisible = mainVisible;
            if (!mainVisible)
            {
                window.Hide();
            }
            else if (!_folded && _ready)
            {
                window.ShowChat(focus: false);
            }
        }

        var main = MainRect();
        if (main != _lastMainRect)
        {
            _lastMainRect = main;
            OnMainMoved(window, main);
        }
    }

    /// <summary>Watches a free chat's main window: once it rests near the chat, the chat attaches.</summary>
    private void TrackMainRest(FloatingChatWindow window, ulong now)
    {
        var main = MainRect();
        if (main != _restMainRect)
        {
            _restMainRect = main;
            _mainChangedAt = now;
            _attachAttempted = false;
        }

        if (!_attachAttempted && now >= _mainChangedAt + AttachRestMilliseconds)
        {
            _attachAttempted = true;
            AttachNearMain(window);
        }
    }

    private void OnMainMoved(FloatingChatWindow window, Rect2I main)
    {
        if (_move is not null)
        {
            return;
        }

        _attachedOffset ??= FloatingChatPlacement.DefaultAttachedOffset(main.Size, _size);
        var next = FloatingChatPlacement.FollowingOffset(
            main,
            _size,
            WorkAreaOf(main),
            _attachedOffset.Value,
            _offset ?? _attachedOffset.Value);
        _offset = next ?? RestingOffset(main);
        PlaceAt(window, main.Position + _offset.Value);
        SettleSide(main, window.Position, attached: true);
    }

    /// <summary>Attaches a `free` chat that the main window came near to.</summary>
    private void AttachNearMain(FloatingChatWindow window)
    {
        if (_move is not null || _folded || IsAttached || !window.Visible || !_mainWindow.Visible)
        {
            return;
        }

        var main = MainRect();
        var contact = FloatingChatMagnet.NearestChatContact(
            FloatingChatMagnet.RectOf(new Rect2I(window.Position, _size)),
            FloatingChatMagnet.RectOf(main),
            FloatingChatMagnet.RectOf(WorkAreaOf(main)));
        if (contact is not { } near || near.Distance > FloatingChatMagnet.Reach)
        {
            return;
        }

        var nearPosition = FloatingChatMagnet.WholePosition(near.X, near.Y);
        _attachedOffset = nearPosition - main.Position;
        _offset = _attachedOffset;
        // Both windows hear of the free chat first, so they show how it attaches.
        _attaching = true;
        EmitMagnet(new Rect2I(window.Position, _size), tension: 0, pressure: 0);
        SavePlacement(ChatWindowPreferences.AttachedPlacement);
        LinkPlacement(window);
        PlaceAt(window, nearPosition);
        _attaching = false;
        EmitMagnet(new Rect2I(window.Position, _size), tension: 0, pressure: 0);
        SettleSide(main, window.Position, attached: true);
        PersistNow();
    }

    /// <summary>Where an attached chat stays once the main window rests. It is always inside the work area.</summary>
    private Vector2I RestingOffset(Rect2I main)
    {
        _attachedOffset ??= FloatingChatPlacement.DefaultAttachedOffset(main.Size, _size);
        var following = FloatingChatPlacement.FollowingOffset(
            main,
            _size,
            WorkAreaOf(main),
            _attachedOffset.Value,
            _offset ?? _attachedOffset.Value);
        if (following is { } offset)
        {
            return offset;
        }

        var position = new Rect2I(main.Position + _attachedOffset.Value, _size);
        var inside = FloatingChatMagnet.NearestChatContact(
            FloatingChatMagnet.RectOf(position),
            FloatingChatMagnet.RectOf(main),
            FloatingChatMagnet.RectOf(WorkAreaOf(main)));
        var kept = inside is { } contact
            ? FloatingChatMagnet.WholePosition(contact.X, contact.Y)
            : FloatingChatPlacement.KeepOnDisplay(position, Displays()).Position;
        return kept - main.Position;
    }

    /// <summary>Puts `attachedOffset` back on the edge of the main window, after one of the two windows changed its size.</summary>
    private void AttachAt(Rect2I main, Vector2I position)
    {
        var contact = FloatingChatMagnet.NearestChatContact(
            FloatingChatMagnet.RectOf(new Rect2I(position, _size)),
            FloatingChatMagnet.RectOf(main),
            Everywhere);
        var placed = contact is { } near
            ? FloatingChatMagnet.WholePosition(near.X, near.Y)
            : position;
        _attachedOffset = placed - main.Position;
        _offset = null;
    }

    /// <summary>
    /// Where the chat is meant to be now. It also updates what depends on the place: the side of
    /// the column and the edges that resize the chat.
    /// </summary>
    private (Vector2I Position, double Tension, double Pressure) Place(FloatingChatWindow window)
    {
        var main = MainRect();
        if (!IsAttached)
        {
            SettleSide(main, _freePosition, attached: false);
            return (_freePosition, 0, 0);
        }

        if (_move is null)
        {
            _offset ??= RestingOffset(main);
            var restingPosition = main.Position + _offset.Value;
            SettleSide(main, restingPosition, attached: true);
            return (restingPosition, 0, 0);
        }

        var hand = _move.Hand;
        var contact = FloatingChatMagnet.NearestChatContact(
            FloatingChatMagnet.RectOf(new Rect2I(hand, _size)),
            FloatingChatMagnet.RectOf(main),
            FloatingChatMagnet.RectOf(WorkAreaOf(main)));
        if (contact is null)
        {
            var kept = FloatingChatPlacement.KeepOnDisplay(new Rect2I(hand, _size), Displays());
            SettleSide(main, kept.Position, attached: true);
            return (kept.Position, 0, 0);
        }

        var near = contact.Value;
        _offset = FloatingChatMagnet.WholePosition(near.X, near.Y) - main.Position;
        var pull = FloatingChatMagnet.PullOnChat(near);
        var position = FloatingChatMagnet.WholePosition(
            near.X + near.Normal.X * pull.Shift,
            near.Y + near.Normal.Y * pull.Shift);
        SettleSide(main, position, attached: true);
        return (position, pull.Tension, pull.Pressure);
    }

    /// <summary>Moves the window to its place and reports the magnet.</summary>
    private void Settle(FloatingChatWindow window)
    {
        var (position, tension, pressure) = Place(window);
        PlaceAt(window, position);
        EmitMagnet(new Rect2I(window.Position, _size), tension, pressure);
    }

    private void SettleSide(Rect2I main, Vector2I chatPosition, bool attached)
    {
        string nextSide = _side;
        string[] nextEdges;
        if (attached)
        {
            var chatRect = FloatingChatMagnet.RectOf(new Rect2I(chatPosition, _size));
            var mainRect = FloatingChatMagnet.RectOf(main);
            var contact = FloatingChatMagnet.NearestChatContact(chatRect, mainRect, Everywhere);
            nextEdges = contact is { } near
                ? FloatingChatMagnet.AttachedResizeEdges(near.Normal)
                : FloatingChatPlacement.AllResizeEdges;
            nextSide = FloatingChatMagnet.ChatSideOf(chatRect, mainRect, _side);
        }
        else
        {
            nextEdges = FloatingChatPlacement.AllResizeEdges;
        }

        var changed = nextSide != _side || !nextEdges.SequenceEqual(_resizeEdges);
        _side = nextSide;
        _resizeEdges = nextEdges;
        if (changed)
        {
            EmitState();
        }
    }

    private void EmitMagnet(Rect2I bounds, double tension, double pressure)
    {
        if (_move is null && !_attaching)
        {
            ClearMagnet();
            return;
        }

        var main = MainRect();
        _magnetShown = true;
        var attached = IsAttached;
        var chatRect = FloatingChatMagnet.RectOf(bounds);
        var mainRect = FloatingChatMagnet.RectOf(main);
        var contact = FloatingChatMagnet.NearestChatContact(
            chatRect,
            mainRect,
            FloatingChatMagnet.RectOf(WorkAreaOf(main)));
        var chat = new ChatMagnetRectPayload(
            bounds.Position.X - main.Position.X,
            bounds.Position.Y - main.Position.Y,
            bounds.Size.X,
            bounds.Size.Y);
        // The message feed fills the whole window, and it has no column.
        var feed = _preferences.Current.Danmaku;
        var relative = FloatingChatMagnet.RectOf(new Rect2I(
            bounds.Position.X - main.Position.X,
            bounds.Position.Y - main.Position.Y,
            bounds.Size.X,
            bounds.Size.Y));
        var panelRect = feed ? relative : FloatingChatMagnet.ChatPanelOf(relative, _side);
        var columnRect = feed ? (MagnetRect?)null : FloatingChatMagnet.ChatColumnOf(relative, _side);
        var state = new ChatMagnetStatePayload(
            attached,
            attached ? 1 : FloatingChatMagnet.Closeness(contact?.Distance),
            tension,
            pressure,
            new ChatMagnetSizePayload(main.Size.X, main.Size.Y),
            chat,
            new ChatMagnetRectPayload(panelRect.X, panelRect.Y, panelRect.Width, panelRect.Height),
            columnRect is { } column
                ? new ChatMagnetRectPayload(column.X, column.Y, column.Width, column.Height)
                : null);
        if (_window is { } window && _ready)
        {
            window.Context.Emit(ChatWindowContracts.ChatMagnetChanged, state);
        }

        _onMagnetChanged?.Invoke(state);
    }

    /** Tells both windows that the magnet shows no longer. */
    private void ClearMagnet()
    {
        if (!_magnetShown)
        {
            return;
        }

        _magnetShown = false;
        if (_window is { } window && _ready)
        {
            window.Context.Emit(ChatWindowContracts.ChatMagnetChanged, null);
        }

        _onMagnetChanged?.Invoke(null);
    }

    private static void PlaceAt(Window window, Vector2I position)
    {
        if (window.Position != position)
        {
            window.Position = position;
        }
    }

    /// <summary>A step of a drag by the grip: the magnet attaches the chat, resists the hand, or tears off.</summary>
    private void MoveTo(FloatingChatWindow window, ChatFloatingMoveToPayload payload)
    {
        var pointer = new Vector2I(payload.X, payload.Y);
        var placed = FloatingChatPlacement.KeepOnDisplay(new Rect2I(pointer, _size), Displays());
        _move ??= new ChatMove(pointer, Vector2I.Zero, attaches: true);
        var hand = pointer + _move.Offset;
        _move.Hand = hand;
        var main = MainRect();

        if (IsAttached)
        {
            var contact = FloatingChatMagnet.NearestChatContact(
                FloatingChatMagnet.RectOf(new Rect2I(hand, _size)),
                FloatingChatMagnet.RectOf(main),
                FloatingChatMagnet.RectOf(WorkAreaOf(main)));
            var pull = contact is { } contactNear ? FloatingChatMagnet.PullOnChat(contactNear) : (ChatPull?)null;
            if (contact is null || pull is { Torn: true })
            {
                // Both windows hear of the step that tears first, so they know if it pulled or pushed.
                if (pull is { } torn)
                {
                    EmitMagnet(new Rect2I(window.Position, _size), torn.Tension, torn.Pressure);
                }

                _move.Attaches = false;
                _move.Offset = Vector2I.Zero;
                _freePosition = placed.Position;
                SavePlacement(ChatWindowPreferences.FreePlacement);
                LinkPlacement(window);
                Settle(window);
                return;
            }

            _attachedOffset = FloatingChatMagnet.WholePosition(contact.Value.X, contact.Value.Y) - main.Position;
            Settle(window);
            return;
        }

        _freePosition = placed.Position;
        ChatContactPoint? nearContact = _mainWindow.Visible
            ? FloatingChatMagnet.NearestChatContact(
                FloatingChatMagnet.RectOf(placed),
                FloatingChatMagnet.RectOf(main),
                FloatingChatMagnet.RectOf(WorkAreaOf(main)))
            : null;
        if (nearContact is { } far && far.Distance > FloatingChatMagnet.Reach)
        {
            _move.Attaches = true;
        }

        if (nearContact is { } near && near.Distance <= FloatingChatMagnet.Reach && _move.Attaches)
        {
            _move.Offset = placed.Position - pointer;
            _move.Hand = placed.Position;
            _attachedOffset = FloatingChatMagnet.WholePosition(near.X, near.Y) - main.Position;
            SavePlacement(ChatWindowPreferences.AttachedPlacement);
            LinkPlacement(window);
            Settle(window);
            return;
        }

        Settle(window);
    }

    /// <summary>The hand let go. An attached chat that it pulled goes back to its place.</summary>
    private void MoveEnd(FloatingChatWindow window)
    {
        if (_move is null)
        {
            return;
        }

        _move = null;
        _offset = null;
        Settle(window);
        PersistNow();
    }

    private void MoveBy(FloatingChatWindow window, ChatFloatingMoveByPayload payload)
    {
        // An attached chat takes its position from the main window.
        if (IsAttached)
        {
            return;
        }

        var scale = DesktopWindowSizing.GetDisplayScale(window);
        var delta = ToNative(new Vector2I(payload.DeltaX, payload.DeltaY), scale);
        var kept = FloatingChatPlacement.KeepOnDisplay(
            new Rect2I(window.Position + delta, _size),
            Displays());
        _size = kept.Size;
        window.Size = kept.Size;
        _freePosition = kept.Position;
        PlaceAt(window, kept.Position);
        SchedulePersist(Time.GetTicksMsec());
    }

    private void ResizeBy(FloatingChatWindow window, ChatFloatingResizeByPayload payload)
    {
        // An edge that the chat shares with the main window stays in place.
        if (!_resizeEdges.Contains(payload.Direction))
        {
            return;
        }

        var scale = DesktopWindowSizing.GetDisplayScale(window);
        var resized = FloatingChatPlacement.ResizeByDelta(
            new Rect2I(window.Position, _size),
            ToNative(new Vector2I(payload.DeltaX, payload.DeltaY), scale),
            payload.Direction,
            window.MinSize);
        // The chat stops growing at the edges of the work area, so the edge under the cursor stays
        // in reach.
        var kept = FloatingChatPlacement.KeepOnDisplay(resized, Displays());
        _size = kept.Size;
        window.Size = kept.Size;
        PlaceAt(window, kept.Position);
        _freePosition = kept.Position;
        if (IsAttached)
        {
            AttachAt(MainRect(), kept.Position);
            Settle(window);
        }

        SchedulePersist(Time.GetTicksMsec());
    }

    private void SchedulePersist(ulong now)
    {
        _persistAt = now + PersistDelayMilliseconds;
    }

    private void PersistNow()
    {
        _persistAt = null;
        if (_window is not { } window)
        {
            return;
        }

        var scale = DesktopWindowSizing.GetDisplayScale(window);
        var settings = _preferences.Current;
        // An attached chat keeps the position of the placement it does not have now.
        var position = IsAttached ? settings.Floating.Position : window.Position;
        var attachedOffset = IsAttached
            ? _attachedOffset ?? settings.Floating.AttachedOffset
            : settings.Floating.AttachedOffset;
        _preferences.Save(settings with
        {
            Floating = new FloatingChatBounds(
                Mathf.RoundToInt(_size.X / scale),
                Mathf.RoundToInt(_size.Y / scale),
                position,
                attachedOffset),
        });
    }

    private Rect2I MainRect()
    {
        return new Rect2I(_mainWindow.Position, _mainWindow.Size);
    }

    private static Rect2I WorkAreaOf(Rect2I bounds)
    {
        var screen = DisplayServer.GetScreenFromRect(new Rect2(bounds.Position, bounds.Size));
        return DisplayServer.ScreenGetUsableRect(
            screen == DisplayServer.InvalidScreen ? 0 : screen);
    }

    private static DisplayArea[] Displays()
    {
        var count = DisplayServer.GetScreenCount();
        var displays = new DisplayArea[count];
        for (var screen = 0; screen < count; screen++)
        {
            displays[screen] = new DisplayArea(
                new Rect2I(
                    DisplayServer.ScreenGetPosition(screen),
                    DisplayServer.ScreenGetSize(screen)),
                DisplayServer.ScreenGetUsableRect(screen));
        }

        return displays;
    }

    private static Vector2I ToNative(Vector2I logical, float scale)
    {
        return new Vector2I(
            Mathf.RoundToInt(logical.X * scale),
            Mathf.RoundToInt(logical.Y * scale));
    }

    /// <summary>A move of the chat by its grip.</summary>
    private sealed class ChatMove(Vector2I hand, Vector2I offset, bool attaches)
    {
        /// <summary>Where the hand puts the chat, before the magnet moves it.</summary>
        public Vector2I Hand = hand;

        /// <summary>From the pointer to <see cref="Hand"/>. A screen edge stops a free chat while the pointer goes on.</summary>
        public Vector2I Offset = offset;

        /// <summary>
        /// False after the hand pulled the chat off, until the chat has left the reach of the
        /// magnet. Without it, a chat that a screen edge keeps near would attach again at once.
        /// </summary>
        public bool Attaches = attaches;
    }
}
