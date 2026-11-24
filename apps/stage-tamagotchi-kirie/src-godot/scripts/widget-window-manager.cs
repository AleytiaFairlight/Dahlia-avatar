using System.Text.Json;
using Eventa;
using GdKirie.EventaAdapter;
using Godot;

/// <summary>
/// Owns widget snapshots, reserved IDs, native windows, and monotonic expiry times.
/// Each reserved ID owns one state record, with an optional snapshot, window, and expiry time.
/// All handlers and expiry checks run on the Godot main thread. Shutdown removes handlers before windows.
/// </summary>
internal sealed class WidgetWindowManager : IDisposable
{
    private readonly Node _owner;
    private readonly Window _mainWindow;
    private readonly KirieEventaJsonRegistry _registry;
    private readonly string _rendererUrl;
    private readonly MicrophonePermissionService _microphonePermissions;
    private readonly Dictionary<string, WidgetState> _widgets = new();
    private readonly Dictionary<string, IEventContext> _contexts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mounted = new(StringComparer.Ordinal);
    private readonly List<Action<string, Dictionary<string, JsonElement>>> _widgetEventListeners = [];
    private readonly Queue<Action> _deferred = new();
    private readonly Lock _deferredGate = new();
    private readonly WidgetIframeRequestCoordinator _iframe;
    private readonly Action _detach;

    /// <summary>
    /// Coerces an add payload before the record is created (the artistry bridge
    /// forces infinite TTL for living-wall widgets). Null keeps the payload as validated.
    /// </summary>
    public Func<WidgetMutationPayload, WidgetMutationPayload>? PushCoercer { get; set; }

    /// <summary>Raised after a widget record is pushed. The artistry bridge listens for triggers.</summary>
    public event Action<WidgetSnapshotPayload>? Pushed;

    /// <summary>Raised after a widget record is updated. The artistry bridge listens for triggers.</summary>
    public event Action<WidgetSnapshotPayload>? Updated;

    public WidgetWindowManager(
        IEventContext context, Node owner, Window mainWindow,
        KirieEventaJsonRegistry registry, string rendererUrl,
        MicrophonePermissionService microphonePermissions)
    {
        _owner = owner;
        _mainWindow = mainWindow;
        _registry = registry;
        _rendererUrl = rendererUrl;
        _microphonePermissions = microphonePermissions;
        _iframe = new WidgetIframeRequestCoordinator(
            HasWidget,
            HasRelay,
            request => RelayIframeRequest(request));
        _detach = Attach(context);
    }

    public Action Attach(IEventContext context, string? rendererWidgetId = null)
    {
        // Each widget window owns its Eventa context, so the sender check from the
        // Electron service (isFromWindow) is structural here: a per-widget context only
        // carries that widget's renderer. The main context attaches with no widget id.
        string? channelId = rendererWidgetId is null
            ? null
            : DahliaWidgetValidation.NormalizeOptionalWidgetId(rendererWidgetId) ?? rendererWidgetId;
        if (channelId is not null)
        {
            _contexts[channelId] = context;
        }

        var registrations = new List<IDisposable>
        {
            context.Subscribe(WidgetContracts.CloseRequested, message =>
            {
                // Only a widget renderer can close itself through this event.
                if (channelId is not null && message.Body.Id == channelId)
                {
                    Remove(channelId);
                }
            }),
            context.RegisterInvokeHandler(WidgetContracts.Add,
                (WidgetMutationPayload payload, CancellationToken _) => Task.FromResult(Add(payload))),
            context.RegisterInvokeHandler(WidgetContracts.Update,
                (WidgetMutationPayload payload, CancellationToken _) => Complete(() => Update(payload))),
            context.RegisterInvokeHandler(WidgetContracts.Fetch,
                (WidgetIdPayload payload, CancellationToken _) =>
                {
                    string id = RequireId(payload.Id);
                    _widgets.TryGetValue(id, out WidgetState? widget);
                    if (id == channelId)
                    {
                        _mounted.Add(id);
                        widget?.Window?.MarkRendererMounted();
                    }

                    return Task.FromResult(widget?.Snapshot);
                }),
            context.RegisterInvokeHandler(WidgetContracts.Prepare,
                (WidgetIdPayload payload, CancellationToken _) => Task.FromResult(Prepare(payload.Id))),
            context.RegisterInvokeHandler(WidgetContracts.Open,
                (WidgetIdPayload payload, CancellationToken _) => Complete(() => Open(string.IsNullOrWhiteSpace(payload.Id) ? Prepare("default") : payload.Id))),
            context.RegisterInvokeHandler(WidgetContracts.Hide,
                (WidgetIdPayload payload, CancellationToken _) => Complete(() => _widgets.GetValueOrDefault(RequireId(payload.Id))?.Window?.Hide())),
            context.RegisterInvokeHandler(WidgetContracts.Remove,
                (WidgetIdPayload payload, CancellationToken _) => Complete(() => Remove(RequireId(payload.Id)))),
            context.RegisterInvokeHandler(WidgetContracts.Clear,
                (EmptyPayload _, CancellationToken _) => Complete(Clear)),
        };

        if (channelId is not null)
        {
            // Iframe relay: the widget window's own renderer publishes result events
            // back to the host, mirroring widgetsIframeRequestResultEvent in Electron.
            registrations.Add(context.RegisterInvokeHandler(WidgetIframeContracts.IframePublish,
                (WidgetIframePublishPayload payload, CancellationToken _) => Complete(() =>
                    PublishWidgetEvent(
                        DahliaWidgetValidation.NormalizeRequiredWidgetId(
                            payload.Id, "id is required to publish a widget iframe event."),
                        DahliaWidgetValidation.ValidateWidgetIframeEvent(payload.Event)))));
            registrations.Add(context.Subscribe(WidgetIframeContracts.IframeRequestResult, message =>
            {
                _iframe.PublishResult(
                    DahliaWidgetValidation.ValidateWidgetIframeRequestResult(message.Body));
            }));
        }

        return () =>
        {
            foreach (IDisposable registration in registrations)
            {
                registration.Dispose();
            }

            if (channelId is not null
                && _contexts.TryGetValue(channelId, out var current)
                && ReferenceEquals(current, context))
            {
                _contexts.Remove(channelId);
            }
        };
    }

    /// <summary>
    /// Reads the current snapshot for a widget id without mutating state.
    /// </summary>
    public WidgetSnapshotPayload? GetSnapshot(string id)
    {
        return _widgets.TryGetValue(id, out WidgetState? widget) ? widget.Snapshot : null;
    }

    /// <summary>
    /// Sends a correlated request to a mounted widget iframe through its renderer.
    /// Mirrors WidgetsWindowManager.requestWidgetIframe in the Electron host.
    /// </summary>
    public Task<Dictionary<string, JsonElement>> RequestWidgetIframeAsync(
        string id,
        Dictionary<string, JsonElement> payload,
        double? timeoutMs = null)
    {
        return _iframe.RequestWidgetIframeAsync(id, payload, timeoutMs);
    }

    /// <summary>
    /// Forwards a renderer event to host listeners (plugin kits consume these).
    /// Mirrors WidgetsWindowManager.publishWidgetEvent in the Electron host.
    /// </summary>
    public void PublishWidgetEvent(string id, Dictionary<string, JsonElement> evt)
    {
        foreach (var listener in _widgetEventListeners.ToArray())
        {
            listener(id, evt);
        }
    }

    /// <summary>
    /// Subscribes to widget iframe events. Returns an unsubscribe action.
    /// Mirrors WidgetsWindowManager.onWidgetEvent in the Electron host.
    /// </summary>
    public Action OnWidgetEvent(Action<string, Dictionary<string, JsonElement>> listener)
    {
        _widgetEventListeners.Add(listener);
        return () => _widgetEventListeners.Remove(listener);
    }

    private bool HasWidget(string id) => _widgets.ContainsKey(id);

    private bool HasRelay(string id) => _contexts.ContainsKey(id) && _mounted.Contains(id);

    private void RelayIframeRequest(WidgetIframeRequestPayload request)
    {
        if (_contexts.TryGetValue(request.Id, out var context))
        {
            context.Emit(WidgetIframeContracts.IframeRequest, request);
        }
    }

    public void Process()
    {
        DrainDeferred();
        ulong now = Time.GetTicksMsec();
        List<string>? expired = null;
        foreach (var pair in _widgets)
        {
            if (pair.Value.ExpiresAt is { } deadline && deadline <= now)
            {
                expired ??= [];
                expired.Add(pair.Key);
            }
        }

        // Remove mutates the registry, so expiry runs after the scan.
        if (expired is not null)
        {
            foreach (var id in expired)
            {
                Remove(id);
            }
        }
    }

    /// <summary>
    /// Queues an action for the Godot main thread. Background continuations
    /// (artistry provider callbacks) must route window mutations through here.
    /// </summary>
    public void Defer(Action action)
    {
        lock (_deferredGate)
        {
            _deferred.Enqueue(action);
        }
    }

    private void DrainDeferred()
    {
        while (true)
        {
            Action? next;
            lock (_deferredGate)
            {
                if (!_deferred.TryDequeue(out next))
                {
                    return;
                }
            }

            try
            {
                next();
            }
            catch (Exception error)
            {
                GD.Print($"[widgets] Deferred update failed: {error.Message}.");
            }
        }
    }

    public void Dispose()
    {
        _detach();
        _iframe.RejectAll();
        _iframe.Dispose();
        Clear();
    }

    private string Prepare(string? id)
    {
        string resolved = DahliaWidgetValidation.NormalizeOptionalWidgetId(id)
            ?? Guid.NewGuid().ToString("N");
        if (!_widgets.ContainsKey(resolved))
        {
            _widgets.Add(resolved, new WidgetState());
        }
        return resolved;
    }

    private string Add(WidgetMutationPayload payload)
    {
        var normalized = DahliaWidgetValidation.ValidateAdd(payload);
        normalized = PushCoercer?.Invoke(normalized) ?? normalized;
        ValidateTtl(normalized.TtlMs);
        string id = Prepare(normalized.Id);
        WidgetState widget = _widgets[id];
        widget.Snapshot = new WidgetSnapshotPayload(
            id, normalized.ComponentName!, normalized.ComponentProps ?? new(),
            normalized.AlwaysOnTop ?? false,
            normalized.Size ?? JsonSerializer.SerializeToElement("m", WidgetJsonContext.Default.String),
            normalized.WindowSize, normalized.TtlMs ?? 0);
        Schedule(widget, normalized.TtlMs ?? 0);
        Open(id);
        if (widget.Snapshot is { } snapshot)
        {
            Pushed?.Invoke(snapshot);
        }

        return id;
    }

    /// <summary>
    /// Applies a partial widget mutation. Public so deferred artistry updates
    /// can run validation on the main thread.
    /// </summary>
    public void Update(WidgetMutationPayload payload)
    {
        var normalized = DahliaWidgetValidation.ValidateUpdate(payload);
        string id = DahliaWidgetValidation.NormalizeRequiredWidgetId(normalized.Id);
        if (!_widgets.TryGetValue(id, out WidgetState? widget) || widget.Snapshot is not { } snapshot)
        {
            throw new ArgumentException($"Unknown widget: {id}");
        }

        ValidateTtl(normalized.TtlMs);
        widget.Snapshot = snapshot with
        {
            ComponentProps = normalized.ComponentProps ?? snapshot.ComponentProps,
            AlwaysOnTop = normalized.AlwaysOnTop ?? snapshot.AlwaysOnTop,
            Size = normalized.Size ?? snapshot.Size,
            WindowSize = normalized.WindowSize ?? snapshot.WindowSize,
            TtlMs = normalized.TtlMs ?? snapshot.TtlMs,
        };
        if (normalized.TtlMs is { } ttl)
        {
            Schedule(widget, ttl);
        }

        widget.Window?.Present(widget.Snapshot);
        Updated?.Invoke(widget.Snapshot);
        if (_contexts.TryGetValue(id, out var context))
        {
            context.Emit(WidgetIframeContracts.RenderUpdate, normalized);
        }
    }

    private static void Schedule(WidgetState widget, double ttl)
    {
        widget.ExpiresAt = ttl > 0 ? Time.GetTicksMsec() + (ulong)ttl : null;
    }

    private void Open(string id)
    {
        if (!_widgets.TryGetValue(id, out WidgetState? widget))
        {
            throw new ArgumentException($"Unknown widget: {id}");
        }

        if (widget.Window is null)
        {
            var scene = ResourceLoader.Load<PackedScene>("res://src-godot/widget-window.tscn");
            var window = scene.Instantiate<Window>();
            _owner.AddChild(window);
            window.CurrentScreen = _mainWindow.CurrentScreen;
            DesktopWindowSizing.ApplyInitialDisplayScale(window);
            DesktopWindowSizing.MoveToUsableCenter(window);
            try
            {
                widget.Window = new WidgetWindow(window, _registry, _rendererUrl, id,
                    _microphonePermissions, this);
                void OnWindowClosed()
                {
                    // A queued window can exit after another widget reuses its ID.
                    if (_widgets.GetValueOrDefault(id) == widget)
                    {
                        Remove(id);
                    }
                }

                window.CloseRequested += OnWindowClosed;
                window.TreeExiting += OnWindowClosed;
            }
            catch
            {
                window.QueueFree();
                throw;
            }
        }

        if (widget.Snapshot is { } snapshot)
        {
            widget.Window.Present(snapshot);
        }
        widget.Window.Show();
    }

    private void Remove(string id)
    {
        // Remove the state before disposal, because QueueFree also triggers TreeExiting.
        if (_widgets.Remove(id, out WidgetState? widget))
        {
            _mounted.Remove(id);
            _iframe.RejectPending(id);
            if (_contexts.TryGetValue(id, out var context))
            {
                context.Emit(WidgetIframeContracts.RenderRemove, new WidgetIdPayload(id));
            }

            widget.Window?.Dispose();
        }
    }

    private void Clear()
    {
        // Snapshot the keys: Remove mutates the registry while the window teardown
        // re-enters Remove through TreeExiting.
        foreach (var id in _widgets.Keys.ToList())
        {
            Remove(id);
        }

        foreach (var context in _contexts.Values.ToList())
        {
            context.Emit(WidgetIframeContracts.RenderClear, new EmptyPayload());
        }

        _iframe.RejectAll();
    }

    private static string RequireId(string? id) =>
        !string.IsNullOrWhiteSpace(id) ? id : throw new ArgumentException("A widget ID is required.");

    private static void ValidateTtl(double? ttl)
    {
        if (ttl is { } value && (!double.IsFinite(value) || value < 0 || value > uint.MaxValue))
        {
            throw new ArgumentOutOfRangeException(nameof(ttl), "Widget expiry must be between zero and 4294967295 milliseconds.");
        }
    }

    private sealed class WidgetState
    {
        public WidgetSnapshotPayload? Snapshot { get; set; }
        public WidgetWindow? Window { get; set; }
        public ulong? ExpiresAt { get; set; }
    }

    private static Task<EmptyPayload> Complete(Action action)
    {
        action();
        return Task.FromResult(new EmptyPayload());
    }
}
