using Eventa;
using GdKirie.EventaAdapter;

/// <summary>
/// The scope that the latest consent note of each chat and lane showed, with
/// the token that names it. A grant keeps that scope only with the token of
/// the latest note, so a note that closed without a decision never sets a
/// later grant. Mirrors <c>ConsentPreviews</c> in
/// <c>computer-use/consent-previews.ts</c>.
/// </summary>
internal sealed class ComputerUseConsentPreviews
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Token, ComputerUseApprovalMode Mode, ComputerUseAutoScope Scope)> _latest = new(StringComparer.Ordinal);

    /// <summary>Names one chat and lane of the single local renderer.</summary>
    internal readonly record struct Note(int RuntimeId, string SessionId, ComputerUseLane Lane);

    /// <summary>Freezes <paramref name="scope"/> under a fresh token, replacing any earlier note.</summary>
    public string Freeze(Note note, ComputerUseApprovalMode mode, ComputerUseAutoScope scope)
    {
        var token = Guid.NewGuid().ToString("D");
        lock (_gate)
        {
            _latest[KeyOf(note)] = (token, mode, scope);
        }

        return token;
    }

    /// <summary>A note gives its scope once, and only to its own token and mode.</summary>
    public ComputerUseAutoScope? Take(Note note, ComputerUseApprovalMode mode, string? token)
    {
        lock (_gate)
        {
            var key = KeyOf(note);
            if (!_latest.TryGetValue(key, out var preview)
                || token is null || preview.Token != token || preview.Mode != mode)
            {
                return null;
            }

            _latest.Remove(key);
            return preview.Scope;
        }
    }

    private static string KeyOf(Note note) => $"{note.RuntimeId}:{note.SessionId}:{note.Lane}";
}

/// <summary>
/// The approval modes of the chats of the single local renderer. A wider
/// mode keeps the scope that its consent note showed, and only the latest
/// note grants it. A remembered mode shows no note and brings no token, so
/// it reads its scope when it applies. Mirrors <c>ApprovalGrants</c> in
/// <c>computer-use/approval-grants.ts</c>; senders are the host's single
/// trusted renderer connection, so the Electron chat-window admission check
/// has no equivalent here.
/// </summary>
internal sealed class ComputerUseApprovalGrants
{
    private readonly ComputerUsePendingActionManager _actions;
    private readonly Func<int> _getRuntimeId;
    private readonly Func<Task<string?>>? _readCommandWorkspace;
    private readonly Func<Task<ComputerUseForegroundApp?>>? _readForegroundApp;
    private readonly ComputerUseConsentPreviews _previews = new();

    public ComputerUseApprovalGrants(
        ComputerUsePendingActionManager actions,
        Func<int> getRuntimeId,
        Func<Task<string?>>? readCommandWorkspace = null,
        Func<Task<ComputerUseForegroundApp?>>? readForegroundApp = null)
    {
        _actions = actions;
        _getRuntimeId = getRuntimeId;
        _readCommandWorkspace = readCommandWorkspace;
        _readForegroundApp = readForegroundApp;
    }

    /// <summary>The frozen scope and token a consent note shows for one wider mode.</summary>
    public async Task<ComputerUseSessionGrantPreviewResult> PreviewAsync(int runtimeId, string sessionId, ComputerUseLane lane, ComputerUseApprovalMode mode)
    {
        var (scope, unavailableReason) = await ComputerUseAutoPolicy.ReadAutoScopeAsync(lane, mode, _readCommandWorkspace, _readForegroundApp).ConfigureAwait(false);
        if (unavailableReason is not null)
        {
            return new ComputerUseSessionGrantPreviewResult(false, null, null, null, unavailableReason);
        }

        var token = _previews.Freeze(new ComputerUseConsentPreviews.Note(runtimeId, sessionId, lane), mode, scope!);
        return new ComputerUseSessionGrantPreviewResult(true, token, scope!.WorkspaceRoot, scope.FrozenAppName, null);
    }

    /// <summary>
    /// Grants one wider mode. A stale token grants nothing
    /// (<c>consent_stale</c>); no token keeps a mode that is already on, and
    /// otherwise reads the scope now.
    /// </summary>
    public async Task<ComputerUseSessionGrantResult> GrantAsync(int runtimeId, string sessionId, ComputerUseLane lane, ComputerUseApprovalMode mode, string? token)
    {
        if (mode == ComputerUseApprovalMode.Ask)
        {
            _actions.SetGrant(lane, sessionId, runtimeId, ComputerUseApprovalMode.Ask);
            return new ComputerUseSessionGrantResult(true, "ask", null);
        }

        var agreed = token is null
            ? null
            : _previews.Take(new ComputerUseConsentPreviews.Note(runtimeId, sessionId, lane), mode, token);
        if (token is not null && agreed is null)
        {
            return new ComputerUseSessionGrantResult(false, null, "consent_stale");
        }

        if (agreed is null && _actions.GrantMode(lane, sessionId, runtimeId) == mode)
        {
            return new ComputerUseSessionGrantResult(true, ModeName(mode), null);
        }

        var scope = agreed;
        if (scope is null)
        {
            var read = await ComputerUseAutoPolicy.ReadAutoScopeAsync(lane, mode, _readCommandWorkspace, _readForegroundApp).ConfigureAwait(false);
            if (read.UnavailableReason is not null)
            {
                return new ComputerUseSessionGrantResult(false, null, read.UnavailableReason);
            }

            scope = read.Scope;
        }

        // The renderer can change while the scope is read. A grant for a renderer that left applies nothing.
        if (runtimeId != _getRuntimeId())
        {
            return new ComputerUseSessionGrantResult(true, ModeName(_actions.GrantMode(lane, sessionId, runtimeId)), null);
        }

        _actions.SetGrant(lane, sessionId, runtimeId, mode, scope!.WorkspaceRoot, scope.FrozenAppName);
        return new ComputerUseSessionGrantResult(true, ModeName(mode), null);
    }

    internal static string ModeName(ComputerUseApprovalMode mode) => mode switch
    {
        ComputerUseApprovalMode.Ask => "ask",
        ComputerUseApprovalMode.Auto => "auto",
        ComputerUseApprovalMode.Full => "full",
        _ => "ask",
    };
}

/// <summary>Options for <see cref="ComputerUseHostApprovals"/>.</summary>
internal sealed class ComputerUseHostApprovalOptions
{
    /// <summary>
    /// Shows a system notification for one waiting action, naming only its
    /// kind (a command can hold a secret), and returns a handle to close when
    /// it settles. Null means notifications stay unsupported, like Electron's
    /// <c>Notification.isSupported()</c> check.
    /// </summary>
    public Func<ComputerUseHostApprovalViewPayload, Action, IDisposable?>? NotifyAway { get; init; }

    /// <summary>Whether a chat window has focus. Null reads as not focused.</summary>
    public Func<bool>? IsChatFocused { get; init; }

    /// <summary>Opens the chat when its approval notification is clicked.</summary>
    public Func<Task>? OpenChat { get; init; }

    /// <summary>Optional log sink for event publishing failures.</summary>
    public Action<string>? Logger { get; init; }

    /// <summary>Clock for expiry deadlines. Defaults to the wall clock.</summary>
    public Func<long>? NowUnixMs { get; init; }
}

/// <summary>
/// The actions that wait for the owner. The chat shows each one as an
/// approval card under its tool call, and the owner decides there. When no
/// chat window has focus, a system notification brings the chat back to the
/// card. The action manager keeps all authority and settlement state; this
/// only carries the waiting actions to the chat windows and the decisions
/// back. Port of Electron's <c>setupHostApprovals</c>
/// (<c>computer-use/host-approvals.ts</c>).
///
/// Kirie differences:
/// - CancellationTokens replace AbortSignals, and the expiry wait is a
///   linked delay instead of a timer.
/// - There is one trusted local renderer, so every surface the host attaches
///   (the chat windows and the runtime context) may list and decide; the
///   Electron chat-window admission check is not repeated.
/// - Notifications are injected: the Godot host owns the platform toast, if
///   it wires one, through <see cref="ComputerUseHostApprovalOptions.NotifyAway"/>.
/// </summary>
internal sealed class ComputerUseHostApprovals : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (ComputerUseHostApprovalViewPayload View, Action<bool> Decide)> _waiting = new(StringComparer.Ordinal);
    private readonly ComputerUsePendingActionManager _actions;
    private readonly ComputerUseHostApprovalOptions _options;
    private readonly Func<long> _nowUnixMs;
    private Func<IReadOnlyList<IEventContext>>? _surfaces;
    private bool _disposed;

    public ComputerUseHostApprovals(ComputerUsePendingActionManager actions, ComputerUseHostApprovalOptions? options = null)
    {
        _actions = actions;
        _options = options ?? new ComputerUseHostApprovalOptions();
        _nowUnixMs = _options.NowUnixMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>Ran, per surface, when an action starts waiting.</summary>
    public event Action<ComputerUseHostApprovalViewPayload>? Presented;

    /// <summary>Ran, per surface, when a waited action ends.</summary>
    public event Action<ComputerUseHostApprovalSettledPayload>? Settled;

    /// <summary>Ran, per surface, when the owner opens an approval notification.</summary>
    public event Action<ComputerUseHostApprovalRevealPayload>? Revealed;

    /// <summary>The views waiting now, in arrival order.</summary>
    public IReadOnlyList<ComputerUseHostApprovalViewPayload> List()
    {
        lock (_gate)
        {
            return _waiting.Values.Select(entry => entry.View).ToList();
        }
    }

    /// <summary>Counts one card decision. False when the action no longer waits.</summary>
    public bool Decide(string actionId, bool approved)
    {
        Action<bool>? decide;
        lock (_gate)
        {
            _waiting.TryGetValue(actionId, out var entry);
            decide = entry.Decide;
        }

        if (decide is null)
        {
            return false;
        }

        decide(approved);
        return true;
    }

    /// <summary>
    /// Waits for the owner to decide on one action. Resolves false when the
    /// action stops waiting first: on <paramref name="signal"/>, at
    /// <paramref name="expiresAt"/>, or on a decision that
    /// <paramref name="isPending"/> no longer allows.
    /// </summary>
    public async Task<bool> AskAsync(
        ComputerUseHostApprovalViewPayload view,
        Func<bool>? isPending = null,
        CancellationToken signal = default,
        long? expiresAt = null)
    {
        if (signal.IsCancellationRequested)
        {
            return false;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = false;
        using var expiry = new CancellationTokenSource();
        IDisposable? notification = null;
        CancellationTokenRegistration abortRegistration = default;

        void Finish(string outcome)
        {
            lock (_gate)
            {
                if (finished)
                {
                    return;
                }

                finished = true;
                _waiting.Remove(view.ActionId);
            }

            expiry.Cancel();
            notification?.Dispose();
            Settled?.Invoke(new ComputerUseHostApprovalSettledPayload(view.ActionId, outcome));
            completion.TrySetResult(outcome == "approved");
        }

        if (expiresAt is not null)
        {
            var delayMs = Math.Max(0, expiresAt.Value - _nowUnixMs());
            _ = Task.Delay(TimeSpan.FromMilliseconds(delayMs), expiry.Token).ContinueWith(
                _ => Finish("closed"), TaskScheduler.Default);
        }

        abortRegistration = signal.Register(() => Finish("closed"));
        lock (_gate)
        {
            _waiting[view.ActionId] = (view, approved =>
                Finish(isPending is not null && !isPending() ? "closed" : approved ? "approved" : "rejected"));
        }

        try
        {
            Presented?.Invoke(view);
            notification = NotifyAway(view);
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            abortRegistration.Dispose();
        }
    }

    /// <summary>
    /// Presents one prepared terminal action and waits for the card decision.
    /// False when the action is not a pending terminal action.
    /// </summary>
    public async Task<bool> PresentAsync(string actionId, CancellationToken cancellationToken = default)
    {
        var action = _actions.Get(actionId);
        if (action?.Terminal is null || action.Status != ComputerUseActionStatus.Pending)
        {
            return false;
        }

        var snapshot = action.Terminal.Snapshot;
        var request = _actions.ValidateRequest(snapshot.RequestId, action.Attribution, allowClosed: true);
        var view = new ComputerUseHostApprovalViewPayload(
            "terminal",
            actionId,
            action.ExpiresAt,
            action.Terminal.ServerName,
            snapshot,
            new ComputerUseApprovalSubmissionPayload(
                request.SessionId,
                request.TurnId,
                request.Text ?? snapshot.Command,
                request.SenderId),
            null, null, null, null, null);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, _actions.RequestSignal(snapshot.RequestId, action.Attribution));
        return await AskAsync(
            view,
            isPending: () => _actions.Get(actionId)?.Status == ComputerUseActionStatus.Pending,
            signal: linked.Token,
            expiresAt: action.ExpiresAt).ConfigureAwait(false);
    }

    /// <summary>
    /// Answers the list and decide channels from one context and publishes
    /// the presented, settled, and reveal events to every surface the
    /// provider returns (the chat windows and the runtime).
    /// </summary>
    public IDisposable Attach(IEventContext context, Func<IReadOnlyList<IEventContext>> surfaces)
    {
        _surfaces = surfaces;
        Action<ComputerUseHostApprovalViewPayload> presented = view => Publish(surface => surface.Emit(ComputerUseEvents.HostApprovalPresented, view));
        Action<ComputerUseHostApprovalSettledPayload> settled = payload => Publish(surface => surface.Emit(ComputerUseEvents.HostApprovalSettled, payload));
        Action<ComputerUseHostApprovalRevealPayload> revealed = payload => Publish(surface => surface.Emit(ComputerUseEvents.HostApprovalReveal, payload));
        Presented += presented;
        Settled += settled;
        Revealed += revealed;
        return new DisposableGroup(
            context.RegisterInvokeHandler(
                ComputerUseEvents.HostApprovalList,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(List().ToList())),
            context.RegisterInvokeHandler(
                ComputerUseEvents.HostApprovalDecide,
                (ComputerUseHostApprovalDecidePayload input, CancellationToken _) =>
                {
                    Decide(input.ActionId, input.Approved);
                    return Task.FromResult(new EmptyPayload());
                }),
            new ActionDisposable(() =>
            {
                Presented -= presented;
                Settled -= settled;
                Revealed -= revealed;
                if (ReferenceEquals(_surfaces, surfaces))
                {
                    _surfaces = null;
                }
            }));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _surfaces = null;
    }

    private IDisposable? NotifyAway(ComputerUseHostApprovalViewPayload view)
    {
        if (_options.NotifyAway is null || _options.IsChatFocused?.Invoke() == true)
        {
            return null;
        }

        return _options.NotifyAway(view, () =>
        {
            bool stillWaiting;
            lock (_gate)
            {
                stillWaiting = _waiting.ContainsKey(view.ActionId);
            }

            if (!stillWaiting)
            {
                return;
            }

            _ = RevealAsync(view.ActionId);
        });
    }

    private async Task RevealAsync(string actionId)
    {
        try
        {
            if (_options.OpenChat is not null)
            {
                await _options.OpenChat().ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            _options.Logger?.Invoke($"Failed to open the chat from an approval notification: {error.Message}");
            return;
        }

        bool stillWaiting;
        lock (_gate)
        {
            stillWaiting = _waiting.ContainsKey(actionId);
        }

        if (stillWaiting)
        {
            Revealed?.Invoke(new ComputerUseHostApprovalRevealPayload(actionId));
        }
    }

    private void Publish(Action<IEventContext> emit)
    {
        var surfaces = _surfaces;
        if (surfaces is null)
        {
            return;
        }

        foreach (var surface in surfaces())
        {
            try
            {
                emit(surface);
            }
            catch (Exception error)
            {
                _options.Logger?.Invoke($"Failed to publish a host approval: {error.Message}");
            }
        }
    }

    private sealed class ActionDisposable(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
