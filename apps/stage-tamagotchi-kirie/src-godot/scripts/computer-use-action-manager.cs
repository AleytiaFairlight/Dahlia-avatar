/// <summary>
/// Approval lifecycle of one pending action. Mirrors
/// <c>PendingActionStatus</c>: an action is approved at most once, a
/// consumed action never regains approval, and a consumed action accepts
/// exactly one execution settlement.
/// </summary>
internal enum ComputerUseActionStatus
{
    Pending,
    Approved,
    Rejected,
    Consumed,
    Cancelled,
    Expired,
}

/// <summary>
/// Which host lane a grant covers. Mirrors <c>TurboLane</c>.
/// </summary>
internal enum ComputerUseLane
{
    Terminal,
    ComputerUse,
}

/// <summary>
/// Ask, Auto, or Full for one lane. Mirrors <c>SessionApprovalMode</c>.
/// A missing or expired grant reads as <see cref="Ask"/>.
/// </summary>
internal enum ComputerUseApprovalMode
{
    Ask,
    Auto,
    Full,
}

/// <summary>
/// One execution settlement for a consumed action. Mirrors
/// <c>PendingActionSettlement</c>.
/// </summary>
internal sealed record ComputerUseActionSettlement(
    string Outcome,
    ComputerUseExecutionState ExecutionState,
    int? ExitCode,
    string? Error,
    long SettledAt);

/// <summary>
/// One host-owned pending approval. Records handed out are detached
/// snapshots: the source, session, turn, call, and arguments bind each
/// approval. Mirrors <c>PendingAction</c>.
/// </summary>
internal sealed class ComputerUsePendingAction
{
    public ComputerUsePendingAction(
        string id,
        ComputerUseAttribution attribution,
        IReadOnlyList<string> argv,
        string command,
        string? target,
        ComputerUseActionStatus status,
        long createdAt,
        long expiresAt,
        ComputerUseActionSettlement? settlement,
        ComputerUseTerminalBinding? terminal)
    {
        Id = id;
        Attribution = attribution;
        Argv = argv;
        Command = command;
        Target = target;
        Status = status;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Settlement = settlement;
        Terminal = terminal;
    }

    public string Id { get; }
    public ComputerUseAttribution Attribution { get; }
    public IReadOnlyList<string> Argv { get; }
    public string Command { get; }
    public string? Target { get; }
    public ComputerUseActionStatus Status { get; internal set; }
    public long CreatedAt { get; }
    public long ExpiresAt { get; }
    public ComputerUseActionSettlement? Settlement { get; internal set; }
    public ComputerUseTerminalBinding? Terminal { get; internal set; }

    /// <summary>Detached copy; the argv list is cloned.</summary>
    public ComputerUsePendingAction Snapshot()
    {
        return new ComputerUsePendingAction(
            Id, Attribution, new List<string>(Argv).AsReadOnly(),
            Command, Target, Status, CreatedAt, ExpiresAt, Settlement, Terminal);
    }
}

/// <summary>
/// An exact prepared Terminal operation bound to the original request.
/// Present only for an exact prepared Terminal operation; native AUV
/// approvals cannot acquire this authority. Mirrors the <c>terminal</c>
/// field of <c>PendingAction</c>.
/// </summary>
internal sealed record ComputerUseTerminalBinding(
    string ServerName,
    ComputerUseTerminalSnapshot Snapshot,
    bool NoticeHandled);

/// <summary>
/// Main-issued origin of one submitted runtime request. Mirrors
/// <c>ChatRequest</c>.
/// </summary>
internal sealed class ComputerUseChatRequest
{
    public ComputerUseChatRequest(string id, string sessionId, string? turnId, string? toolCallId, int senderId, long createdAt, long expiresAt, string? text = null)
    {
        Id = id;
        SessionId = sessionId;
        TurnId = turnId;
        ToolCallId = toolCallId;
        SenderId = senderId;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Text = text;
    }

    public string Id { get; }
    public string SessionId { get; }
    public string? TurnId { get; }
    public string? ToolCallId { get; }
    public int SenderId { get; }
    public long CreatedAt { get; }
    public long ExpiresAt { get; }

    /// <summary>The submitted chat text, shown on a terminal approval card. Null when the renderer sent none.</summary>
    public string? Text { get; }
    public bool Closed { get; internal set; }
    public bool Cancelled { get; internal set; }

    public ComputerUseChatRequest Snapshot()
    {
        var copy = new ComputerUseChatRequest(Id, SessionId, TurnId, ToolCallId, SenderId, CreatedAt, ExpiresAt, Text);
        copy.Closed = Closed;
        copy.Cancelled = Cancelled;
        return copy;
    }
}

/// <summary>
/// The Auto lane grant for one session: workspace, frozen desktop app, and
/// review memory. Mirrors the <c>StoredGrant</c> auto shape.
/// </summary>
internal sealed record ComputerUseAutoGrant(
    CancellationToken Signal,
    string? WorkspaceRoot,
    string? FrozenAppName);

/// <summary>One lane grant as the chat menu reads it. Mirrors <c>ApprovalGrantDetails</c>.</summary>
internal sealed record ComputerUseGrantDetails(
    ComputerUseApprovalMode Mode,
    long? ExpiresAt,
    string? WorkspaceRoot,
    string? FrozenAppName);

/// <summary>
/// Host-owned pending-action store and minimal approval contract. Enforces
/// single-use atomic approval consumption, parameter matching, attribution
/// verification, and conservative target-binding preconditions.
///
/// Port of Electron's
/// <c>src/main/services/airi/computer-use/action-manager.ts</c>
/// (<c>PendingActionManager</c>, <c>extractTarget</c>,
/// <c>verifyExecutionPreconditions</c>) plus the grant/review-cache surface
/// used by <c>requests.ts</c>, <c>auto-policy.ts</c>, and the terminal
/// approval queue.
///
/// Kirie differences:
/// - The Electron <c>WebContents</c> sender id is the host's single local
///   renderer connection id (see <c>ComputerUseAttribution</c>).
/// - Auto-grant expiry is evaluated lazily on access instead of with a host
///   timer; an expired grant reads as Ask, exactly like the timer path.
/// - Signals are <c>CancellationToken</c>, not <c>AbortSignal</c>.
/// All public records are detached snapshots; every mutation holds one lock.
/// </summary>
internal sealed class ComputerUsePendingActionManager
{
    /// <summary>One Auto grant reviews many turns; the map drops the oldest past this size.</summary>
    public const int AutoReviewCacheMax = 256;

    /// <summary>Auto stands in for the user only until this deadline, then the lane returns to Ask.</summary>
    public const long AutoGrantTtlMs = 30 * 60_000;

    /// <summary>
    /// Commands that inject user input into the OS. These MUST be bound to an
    /// explicit target window/app to prevent accidental foreground divergence.
    /// Mirrors <c>MUTATING_INPUT_COMMANDS</c>.
    /// </summary>
    public static readonly HashSet<string> MutatingInputCommands = new(StringComparer.Ordinal)
    {
        "input.clickPoint",
        "input.typeText",
        "input.pasteText",
        "input.key",
        "input.keys",
        "input.pressKeys",
        "input.holdKeys",
        "input.keyboard",
        "input.moveMouse",
        "input.scrollPoint",
        "input.drag",
        "input.scroll",
        "input.scrollUntil",
        "input.focusText",
        "input.axFocusText",
        "screen.clickText",
        "window.clickText",
    };

    private const long DefaultTtlMs = 60_000;
    private const long RequestTtlMs = 15 * 60_000;
    private const int MaxRequests = 1024;

    private sealed class StoredGrant
    {
        public StoredGrant(ComputerUseApprovalMode mode)
        {
            Mode = mode;
            Controller = new CancellationTokenSource();
            ReviewCache = new Dictionary<string, string>(StringComparer.Ordinal);
            ReviewOrder = new Queue<string>();
        }

        public ComputerUseApprovalMode Mode { get; }
        public CancellationTokenSource Controller { get; }
        public long? ExpiresAt { get; set; }
        public string? WorkspaceRoot { get; set; }
        public string? FrozenAppName { get; set; }
        public Dictionary<string, string> ReviewCache { get; }
        public Queue<string> ReviewOrder { get; }
    }

    private sealed class RequestEntry
    {
        public RequestEntry(ComputerUseChatRequest record)
        {
            Record = record;
            Cancel = new CancellationTokenSource();
        }

        public ComputerUseChatRequest Record { get; }
        public CancellationTokenSource Cancel { get; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, ComputerUsePendingAction> _actions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RequestEntry> _requests = new(StringComparer.Ordinal);
    private readonly Dictionary<(ComputerUseLane Lane, int SenderId), Dictionary<string, StoredGrant>> _grants = new();
    private readonly long _defaultTtlMs;
    private readonly long _autoGrantTtlMs;
    private readonly Func<long> _nowUnixMs;

    public ComputerUsePendingActionManager(long? defaultTtlMs = null, long? autoGrantTtlMs = null, Func<long>? nowUnixMs = null)
    {
        _defaultTtlMs = defaultTtlMs ?? DefaultTtlMs;
        _autoGrantTtlMs = autoGrantTtlMs ?? AutoGrantTtlMs;
        _nowUnixMs = nowUnixMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Extracts the explicit target from command argv. Matches
    /// <c>--target &lt;val&gt;</c>, <c>--target=&lt;val&gt;</c>, or
    /// <c>app.activate &lt;app&gt;</c>. Mirrors <c>extractTarget</c>.
    /// </summary>
    public static string? ExtractTarget(IReadOnlyList<string> argv)
    {
        for (var i = 0; i < argv.Count; i++)
        {
            var item = argv[i];
            if (item == "--target" && i + 1 < argv.Count && !argv[i + 1].StartsWith("-", StringComparison.Ordinal))
            {
                return argv[i + 1];
            }

            if (item.StartsWith("--target=", StringComparison.Ordinal))
            {
                var value = item["--target=".Length..];
                if (value.Length > 0)
                {
                    return value;
                }
            }
        }

        if (argv.Count >= 3 && argv[0] == "invoke" && argv[1] == "app.activate" && !argv[2].StartsWith("-", StringComparison.Ordinal))
        {
            return argv[2];
        }

        return null;
    }

    /// <summary>
    /// Verifies execution preconditions for one concrete command. Rejects
    /// unbound foreground input mutations. A CLI flag alone never proves
    /// delivery, so target-bound input stays closed until the executor
    /// supplies a target-bound execution contract. Mirrors
    /// <c>verifyExecutionPreconditions</c>.
    /// </summary>
    public static string? VerifyExecutionPreconditions(string command, IReadOnlyList<string> argv)
    {
        var target = ExtractTarget(argv);
        if (MutatingInputCommands.Contains(command) && target is null)
        {
            throw new InvalidOperationException(
                $"Precondition failed: Mutating operation '{command}' is rejected: operation is unbound from an explicit target window or app (--target is required).");
        }

        if (MutatingInputCommands.Contains(command))
        {
            throw new InvalidOperationException($"Target-bound input execution is not enabled for '{command}'.");
        }

        return target;
    }

    private static string StatusName(ComputerUseActionStatus status) => status switch
    {
        ComputerUseActionStatus.Pending => "pending",
        ComputerUseActionStatus.Approved => "approved",
        ComputerUseActionStatus.Rejected => "rejected",
        ComputerUseActionStatus.Consumed => "consumed",
        ComputerUseActionStatus.Cancelled => "cancelled",
        ComputerUseActionStatus.Expired => "expired",
        _ => "unknown",
    };

    private static string NewActionId() => "act_" + Guid.NewGuid().ToString("N");

    private static string NewRequestId() => "req_" + Guid.NewGuid().ToString("N");

    // -- Chat requests ----------------------------------------------------

    /// <summary>
    /// Captures a normal Chat submission before provider startup. The caller
    /// supplies the independently verified host source. Mirrors
    /// <c>registerRequest</c>.
    /// </summary>
    public ComputerUseChatRequest RegisterRequest(string sessionId, string? turnId, string? toolCallId, int senderId, string? text = null)
    {
        if (senderId <= 0)
        {
            throw new InvalidOperationException("A Host request requires a verified Runtime source.");
        }

        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Contains('\0'))
        {
            throw new InvalidOperationException("A Host request requires a non-empty session id.");
        }

        lock (_gate)
        {
            var now = _nowUnixMs();
            var swept = false;
            foreach (var entry in new List<RequestEntry>(_requests.Values))
            {
                if (now >= entry.Record.ExpiresAt)
                {
                    CancelRequestLocked(entry.Record.Id, entry.Record.SenderId);
                    swept = true;
                }
            }

            if (swept)
            {
                var doomed = new List<string>();
                foreach (var (id, action) in _actions)
                {
                    if (action.Terminal is not null && action.Terminal.NoticeHandled && !_requests.ContainsKey(action.Terminal.Snapshot.RequestId))
                    {
                        doomed.Add(id);
                    }
                }

                foreach (var id in doomed)
                {
                    _actions.Remove(id);
                }
            }

            if (_requests.Count >= MaxRequests)
            {
                throw new InvalidOperationException("Too many active Host requests.");
            }

            var request = new ComputerUseChatRequest(
                NewRequestId(), sessionId.Trim(), turnId, toolCallId, senderId, now, now + RequestTtlMs, text);
            _requests.Add(request.Id, new RequestEntry(request));
            return request.Snapshot();
        }
    }

    // -- Grants -----------------------------------------------------------

    private StoredGrant? LiveGrantLocked(ComputerUseLane lane, string sessionId, int? senderId)
    {
        if (senderId is null)
        {
            return null;
        }

        if (!_grants.TryGetValue((lane, senderId.Value), out var sessions))
        {
            return null;
        }

        if (!sessions.TryGetValue(sessionId, out var grant))
        {
            return null;
        }

        if (grant.Mode == ComputerUseApprovalMode.Auto && grant.ExpiresAt.HasValue && _nowUnixMs() >= grant.ExpiresAt.Value)
        {
            ClearGrantLocked(lane, sessionId, senderId.Value);
            return null;
        }

        return grant;
    }

    private void ClearGrantLocked(ComputerUseLane lane, string sessionId, int senderId)
    {
        if (!_grants.TryGetValue((lane, senderId), out var sessions))
        {
            return;
        }

        if (!sessions.TryGetValue(sessionId, out var grant))
        {
            return;
        }

        sessions.Remove(sessionId);
        if (sessions.Count == 0)
        {
            _grants.Remove((lane, senderId));
        }

        try
        {
            grant.Controller.Cancel();
        }
        catch
        {
            // Revocation must not throw; waiters observe the token.
        }
    }

    /// <summary>Ask, Auto, or Full for one lane. A missing or expired grant is Ask.</summary>
    public ComputerUseApprovalMode GrantMode(ComputerUseLane lane, string sessionId, int? senderId)
    {
        lock (_gate)
        {
            return LiveGrantLocked(lane, sessionId, senderId)?.Mode ?? ComputerUseApprovalMode.Ask;
        }
    }

    /// <summary>
    /// The grant a chat menu reads: its mode, when Auto returns to Ask, and the
    /// scope it keeps. Mirrors <c>grantDetails</c> / <c>ApprovalGrantDetails</c>.
    /// </summary>
    public ComputerUseGrantDetails GrantDetails(ComputerUseLane lane, string sessionId, int? senderId)
    {
        lock (_gate)
        {
            var grant = LiveGrantLocked(lane, sessionId, senderId);
            return grant is null
                ? new ComputerUseGrantDetails(ComputerUseApprovalMode.Ask, null, null, null)
                : new ComputerUseGrantDetails(grant.Mode, grant.ExpiresAt, grant.WorkspaceRoot, grant.FrozenAppName);
        }
    }

    /// <summary>The Full signal. Auto does not reuse it: a present signal means the dialog is skipped entirely.</summary>
    public bool HasFullGrant(ComputerUseLane lane, string sessionId, int? senderId, out CancellationToken signal)
    {
        lock (_gate)
        {
            var grant = LiveGrantLocked(lane, sessionId, senderId);
            if (grant?.Mode == ComputerUseApprovalMode.Full)
            {
                signal = grant.Controller.Token;
                return true;
            }

            signal = CancellationToken.None;
            return false;
        }
    }

    /// <summary>The Auto signal, workspace, frozen desktop app, and review memory. Full and Ask have none.</summary>
    public ComputerUseAutoGrant? GetAutoGrant(ComputerUseLane lane, string sessionId, int? senderId)
    {
        lock (_gate)
        {
            var grant = LiveGrantLocked(lane, sessionId, senderId);
            if (grant?.Mode != ComputerUseApprovalMode.Auto)
            {
                return null;
            }

            return new ComputerUseAutoGrant(grant.Controller.Token, grant.WorkspaceRoot, grant.FrozenAppName);
        }
    }

    /// <summary>
    /// Stores one lane grant after the owner agrees to it in the chat.
    /// Replacing or clearing a grant aborts reviews and dispatches that have
    /// not started, but the same mode with the same scope keeps the grant,
    /// its reviews, and its dispatches; Auto starts its time again. Command
    /// Auto keeps the workspace shown in the consent.
    /// </summary>
    public void SetGrant(ComputerUseLane lane, string sessionId, int senderId, ComputerUseApprovalMode mode, string? workspaceRoot = null, string? frozenAppName = null)
    {
        lock (_gate)
        {
            frozenAppName = frozenAppName?.Trim();
            var current = LiveGrantLocked(lane, sessionId, senderId);
            if (current is not null && current.Mode == mode
                && current.WorkspaceRoot == workspaceRoot && current.FrozenAppName == frozenAppName)
            {
                if (current.Mode == ComputerUseApprovalMode.Auto)
                {
                    current.ExpiresAt = _nowUnixMs() + _autoGrantTtlMs;
                }

                return;
            }

            ClearGrantLocked(lane, sessionId, senderId);
            if (mode == ComputerUseApprovalMode.Ask)
            {
                return;
            }

            if (mode == ComputerUseApprovalMode.Auto && lane == ComputerUseLane.Terminal && string.IsNullOrEmpty(workspaceRoot))
            {
                throw new InvalidOperationException("Command Auto requires a workspace.");
            }

            if (mode == ComputerUseApprovalMode.Auto && lane == ComputerUseLane.ComputerUse && string.IsNullOrEmpty(frozenAppName))
            {
                throw new InvalidOperationException("Computer Use Auto requires a frozen application.");
            }

            var grant = new StoredGrant(mode);
            if (mode == ComputerUseApprovalMode.Auto)
            {
                grant.ExpiresAt = _nowUnixMs() + _autoGrantTtlMs;
            }

            grant.WorkspaceRoot = workspaceRoot;
            grant.FrozenAppName = frozenAppName;
            if (!_grants.TryGetValue((lane, senderId), out var sessions))
            {
                sessions = new Dictionary<string, StoredGrant>(StringComparer.Ordinal);
                _grants[(lane, senderId)] = sessions;
            }

            sessions[sessionId] = grant;
        }
    }

    /// <summary>A previous review of this exact card during the current Auto grant.</summary>
    public string? CachedReview(ComputerUseLane lane, string sessionId, int? senderId, string card)
    {
        lock (_gate)
        {
            var grant = LiveGrantLocked(lane, sessionId, senderId);
            if (grant?.Mode != ComputerUseApprovalMode.Auto)
            {
                return null;
            }

            return grant.ReviewCache.TryGetValue(card, out var verdict) ? verdict : null;
        }
    }

    /// <summary>Remembers a review only while that Auto grant is still current.</summary>
    public void RememberReview(ComputerUseLane lane, string sessionId, int? senderId, string card, string verdict)
    {
        lock (_gate)
        {
            var grant = LiveGrantLocked(lane, sessionId, senderId);
            if (grant?.Mode != ComputerUseApprovalMode.Auto)
            {
                return;
            }

            if (!grant.ReviewCache.ContainsKey(card) && grant.ReviewCache.Count >= AutoReviewCacheMax)
            {
                var oldest = grant.ReviewOrder.Dequeue();
                grant.ReviewCache.Remove(oldest);
            }

            if (!grant.ReviewCache.ContainsKey(card))
            {
                grant.ReviewOrder.Enqueue(card);
            }

            grant.ReviewCache[card] = verdict;
        }
    }

    /// <summary>Only the host calls this after a user decision in the native confirmation dialog.</summary>
    public void SetTurbo(ComputerUseLane lane, string sessionId, int senderId, bool enabled)
    {
        SetGrant(lane, sessionId, senderId, enabled ? ComputerUseApprovalMode.Full : ComputerUseApprovalMode.Ask);
    }

    // -- Request validation -----------------------------------------------

    /// <summary>
    /// Resolves the host record and rejects replacement labels or execution
    /// sources. Closed runs admit no new tools. Mirrors
    /// <c>validateRequest</c>.
    /// </summary>
    public ComputerUseChatRequest ValidateRequest(string id, ComputerUseAttribution attribution, bool allowClosed = false)
    {
        lock (_gate)
        {
            if (!_requests.TryGetValue(id, out var entry))
            {
                throw new InvalidOperationException($"Unknown Host request '{id}'.");
            }

            var request = entry.Record;
            if (request.SenderId != attribution.SenderId
                || !string.Equals(request.SessionId, attribution.SessionId, StringComparison.Ordinal)
                || !string.Equals(request.TurnId, attribution.TurnId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Host request source or routing labels do not match the original submission.");
            }

            if (request.Cancelled)
            {
                throw new InvalidOperationException("Host request was cancelled.");
            }

            if (_nowUnixMs() >= request.ExpiresAt)
            {
                throw new InvalidOperationException("Host request has expired.");
            }

            if (request.Closed && !allowClosed)
            {
                throw new InvalidOperationException("Host request is closed to new tool calls.");
            }

            return request.Snapshot();
        }
    }

    /// <summary>
    /// Releases completed Terminal records after Notice handling and the
    /// request's replay protection end.
    /// </summary>
    public void FinishTerminalAction(string id)
    {
        lock (_gate)
        {
            if (!_actions.TryGetValue(id, out var action) || action.Terminal is null)
            {
                return;
            }

            if (action.Settlement is null && action.Status != ComputerUseActionStatus.Expired)
            {
                return;
            }

            if (_requests.ContainsKey(action.Terminal.Snapshot.RequestId))
            {
                action.Terminal = action.Terminal with { NoticeHandled = true };
            }
            else
            {
                _actions.Remove(id);
            }
        }
    }

    /// <summary>
    /// Ends new-tool admission without cancelling actions that already wait
    /// for an independent approval.
    /// </summary>
    public void FinishRequest(string id, int senderId)
    {
        lock (_gate)
        {
            if (!_requests.TryGetValue(id, out var entry) || entry.Record.SenderId != senderId)
            {
                throw new InvalidOperationException("Host request source does not match.");
            }

            if (HasTerminalActionLocked(id))
            {
                entry.Record.Closed = true;
            }
            else
            {
                _requests.Remove(id);
            }
        }
    }

    private bool HasTerminalActionLocked(string requestId)
    {
        foreach (var action in _actions.Values)
        {
            if (action.Terminal is not null && action.Terminal.Snapshot.RequestId == requestId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Invalidates an original request. Existing dispatches keep their real
    /// settlement.
    /// </summary>
    public int CancelRequest(string id, int senderId)
    {
        lock (_gate)
        {
            return CancelRequestLocked(id, senderId);
        }
    }

    private int CancelRequestLocked(string id, int senderId)
    {
        if (!_requests.TryGetValue(id, out var entry) || entry.Record.SenderId != senderId)
        {
            throw new InvalidOperationException("Host request source does not match.");
        }

        var record = entry.Record;
        var cancelled = CancelInvocationLocked(new ComputerUseAttribution(record.SessionId, record.TurnId, null, record.SenderId), null);
        if (!HasTerminalActionLocked(id))
        {
            _requests.Remove(id);
        }

        return cancelled;
    }

    /// <summary>
    /// Cancels a queued notice through the existing request owner, without
    /// revoking a committed executor operation.
    /// </summary>
    public CancellationToken RequestSignal(string id, ComputerUseAttribution attribution, bool allowClosed = true)
    {
        lock (_gate)
        {
            ValidateRequest(id, attribution, allowClosed);
            if (!_requests.TryGetValue(id, out var entry))
            {
                throw new InvalidOperationException($"Unknown Host request '{id}'.");
            }

            return entry.Cancel.Token;
        }
    }

    // -- Pending actions --------------------------------------------------

    /// <summary>Registers a new pending action for a mutating command.</summary>
    public ComputerUsePendingAction CreatePendingAction(ComputerUseAttribution attribution, IReadOnlyList<string> argv, long? ttlMs = null)
    {
        if (attribution.TurnId is null || attribution.ToolCallId is null || attribution.SenderId is null
            || attribution.SenderId <= 0)
        {
            throw new InvalidOperationException("Pending actions require a session, turn, tool call and verified sender.");
        }

        var frozen = new List<string>(argv).AsReadOnly();
        var classification = ComputerUseClassifier.Classify(frozen);
        if (classification.Category != AuvCommandCategory.Mutating)
        {
            throw new InvalidOperationException(
                $"Only mutating commands require a PendingAction; received '{classification.Category}'.");
        }

        lock (_gate)
        {
            var now = _nowUnixMs();
            var action = new ComputerUsePendingAction(
                NewActionId(),
                attribution,
                frozen,
                classification.Command ?? "unknown",
                ExtractTarget(frozen),
                ComputerUseActionStatus.Pending,
                now,
                now + (ttlMs ?? _defaultTtlMs),
                null,
                null);
            _actions.Add(action.Id, action);
            return action.Snapshot();
        }
    }

    /// <summary>
    /// Binds a prepared local Terminal operation to the original request and
    /// the actual model call input. Mirrors <c>createTerminalAction</c>.
    /// </summary>
    public ComputerUsePendingAction CreateTerminalAction(
        string requestId,
        ComputerUseAttribution attribution,
        string serverName,
        ComputerUseTerminalSnapshot snapshot,
        IReadOnlyDictionary<string, object?> arguments)
    {
        lock (_gate)
        {
            var request = ValidateRequest(requestId, attribution);
            if (attribution.ToolCallId is null)
            {
                throw new InvalidOperationException("A Terminal action requires the original tool call ID.");
            }

            if (snapshot.RequestId != request.Id || snapshot.ToolCallId != attribution.ToolCallId)
            {
                throw new InvalidOperationException("The prepared operation belongs to a different Host request or tool call.");
            }

            foreach (var key in arguments.Keys)
            {
                if (key != "command" && key != "cwd" && key != "timeoutMs")
                {
                    throw new InvalidOperationException("The prepared Terminal operation differs from the original tool arguments.");
                }
            }

            if (!arguments.TryGetValue("command", out var command) || command as string != snapshot.Command)
            {
                throw new InvalidOperationException("The prepared Terminal operation differs from the original tool arguments.");
            }

            arguments.TryGetValue("cwd", out var cwd);
            var normalizedCwd = cwd is string cwdText ? (string.IsNullOrWhiteSpace(cwdText) ? null : cwdText.Trim()) : null;
            if (normalizedCwd is not null && normalizedCwd.Length == 0)
            {
                normalizedCwd = null;
            }

            if (!string.Equals(normalizedCwd, snapshot.RequestedCwd, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The prepared Terminal operation differs from the original tool arguments.");
            }

            arguments.TryGetValue("timeoutMs", out var timeoutMs);
            if (timeoutMs is not null && !TimeoutEquals(timeoutMs, snapshot.TimeoutMs))
            {
                throw new InvalidOperationException("The prepared Terminal operation differs from the original tool arguments.");
            }

            foreach (var existing in _actions.Values)
            {
                if (existing.Terminal is not null
                    && existing.Terminal.Snapshot.RequestId == request.Id
                    && string.Equals(existing.Attribution.ToolCallId, attribution.ToolCallId, StringComparison.Ordinal))
                {
                    if (existing.Terminal.ServerName != serverName || existing.Terminal.Snapshot.CanonicalKey() != snapshot.CanonicalKey())
                    {
                        throw new InvalidOperationException("The original tool call already identifies another immutable operation.");
                    }

                    return existing.Snapshot();
                }
            }

            var now = _nowUnixMs();
            var action = new ComputerUsePendingAction(
                NewActionId(),
                new ComputerUseAttribution(request.SessionId, request.TurnId, attribution.ToolCallId, request.SenderId),
                new List<string>([snapshot.Shell, .. snapshot.Argv]).AsReadOnly(),
                "terminal_exec",
                null,
                ComputerUseActionStatus.Pending,
                now,
                Math.Min(now + _defaultTtlMs, request.ExpiresAt),
                null,
                new ComputerUseTerminalBinding(serverName, snapshot, false));
            _actions.Add(action.Id, action);
            return action.Snapshot();
        }
    }

    private static bool TimeoutEquals(object? actual, double? expected)
    {
        if (expected is null)
        {
            return actual is null;
        }

        return actual switch
        {
            double d => d == expected.Value,
            float f => f == expected.Value,
            long l => l == expected.Value,
            int i => i == expected.Value,
            _ => false,
        };
    }

    private ComputerUsePendingAction? ReadLocked(string id)
    {
        if (!_actions.TryGetValue(id, out var action))
        {
            return null;
        }

        if ((action.Status == ComputerUseActionStatus.Pending || action.Status == ComputerUseActionStatus.Approved)
            && _nowUnixMs() >= action.ExpiresAt)
        {
            action.Status = ComputerUseActionStatus.Expired;
        }

        return action;
    }

    /// <summary>Current approval state as a detached snapshot.</summary>
    public ComputerUsePendingAction? Get(string id)
    {
        lock (_gate)
        {
            return ReadLocked(id)?.Snapshot();
        }
    }

    /// <summary>Approves a pending action.</summary>
    public ComputerUsePendingAction Approve(string id)
    {
        lock (_gate)
        {
            var action = ReadLocked(id) ?? throw new InvalidOperationException($"Pending action '{id}' not found.");
            if (action.Status == ComputerUseActionStatus.Expired)
            {
                throw new InvalidOperationException($"Pending action '{id}' has expired.");
            }

            if (action.Status != ComputerUseActionStatus.Pending)
            {
                throw new InvalidOperationException($"Pending action '{id}' cannot be approved: current status is '{StatusName(action.Status)}'.");
            }

            action.Status = ComputerUseActionStatus.Approved;
            return action.Snapshot();
        }
    }

    /// <summary>Rejects a pending action.</summary>
    public ComputerUsePendingAction Reject(string id, string? reason = null)
    {
        lock (_gate)
        {
            var action = ReadLocked(id) ?? throw new InvalidOperationException($"Pending action '{id}' not found.");
            if (action.Status != ComputerUseActionStatus.Pending)
            {
                throw new InvalidOperationException($"Pending action '{id}' cannot be rejected: current status is '{StatusName(action.Status)}'.");
            }

            action.Status = ComputerUseActionStatus.Rejected;
            action.Settlement = new ComputerUseActionSettlement("failed", ComputerUseExecutionState.NotExecuted, null, reason ?? "Rejected by human reviewer", _nowUnixMs());
            return action.Snapshot();
        }
    }

    /// <summary>Cancels a pending or approved action.</summary>
    public ComputerUsePendingAction Cancel(string id, string? reason = null)
    {
        lock (_gate)
        {
            var action = ReadLocked(id) ?? throw new InvalidOperationException($"Pending action '{id}' not found.");
            if (action.Status != ComputerUseActionStatus.Pending && action.Status != ComputerUseActionStatus.Approved)
            {
                throw new InvalidOperationException($"Pending action '{id}' cannot be cancelled: current status is '{StatusName(action.Status)}'.");
            }

            action.Status = ComputerUseActionStatus.Cancelled;
            action.Settlement = new ComputerUseActionSettlement("failed", ComputerUseExecutionState.NotExecuted, null, reason ?? "Cancelled", _nowUnixMs());
            return action.Snapshot();
        }
    }

    private ComputerUsePendingAction ValidateActionLocked(string id, IReadOnlyList<string> argv, ComputerUseAttribution attribution, bool terminal)
    {
        var action = ReadLocked(id) ?? throw new InvalidOperationException($"Pending action '{id}' not found.");
        if (action.Status == ComputerUseActionStatus.Consumed)
        {
            throw new InvalidOperationException($"Pending action '{id}' has already been consumed (replay rejected).");
        }

        if (action.Status == ComputerUseActionStatus.Expired)
        {
            throw new InvalidOperationException($"Pending action '{id}' has expired.");
        }

        if (action.Status == ComputerUseActionStatus.Pending)
        {
            throw new InvalidOperationException($"Pending action '{id}' has not been approved.");
        }

        if (action.Status == ComputerUseActionStatus.Rejected)
        {
            throw new InvalidOperationException($"Pending action '{id}' was rejected.");
        }

        if (action.Status == ComputerUseActionStatus.Cancelled)
        {
            throw new InvalidOperationException($"Pending action '{id}' was cancelled.");
        }

        if (action.Status != ComputerUseActionStatus.Approved)
        {
            throw new InvalidOperationException($"Pending action '{id}' is not in approved state: '{StatusName(action.Status)}'.");
        }

        if ((action.Terminal is not null) != terminal)
        {
            throw new InvalidOperationException("The approval belongs to another execution kind.");
        }

        if (action.Argv.Count != argv.Count || !action.Argv.SequenceEqual(argv, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"Pending action '{id}' parameter mismatch: approved arguments do not match requested execution arguments.");
        }

        if (!string.Equals(action.Attribution.SessionId, attribution.SessionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Pending action '{id}' attribution mismatch: action was authorized for session '{action.Attribution.SessionId}', but requested by session '{attribution.SessionId}'.");
        }

        if (!string.Equals(action.Attribution.TurnId, attribution.TurnId, StringComparison.Ordinal)
            || !string.Equals(action.Attribution.ToolCallId, attribution.ToolCallId, StringComparison.Ordinal)
            || action.Attribution.SenderId != attribution.SenderId)
        {
            throw new InvalidOperationException($"Pending action '{id}' attribution mismatch: turn, tool call, or source differs from the approved request.");
        }

        if (action.Terminal is not null)
        {
            ValidateRequest(action.Terminal.Snapshot.RequestId, attribution, allowClosed: true);
        }
        else
        {
            VerifyExecutionPreconditions(action.Command, action.Argv);
        }

        return action;
    }

    /// <summary>Checks admission before queueing without consuming the approval.</summary>
    public void Validate(string id, IReadOnlyList<string> argv, ComputerUseAttribution attribution)
    {
        lock (_gate)
        {
            ValidateActionLocked(id, argv, attribution, terminal: false);
        }
    }

    /// <summary>
    /// Commits host dispatch after expiry, request, and argument checks. It
    /// does not confirm native execution.
    /// </summary>
    public ComputerUsePendingAction Consume(string id, IReadOnlyList<string> argv, ComputerUseAttribution attribution)
    {
        lock (_gate)
        {
            var action = ValidateActionLocked(id, argv, attribution, terminal: false);
            action.Status = ComputerUseActionStatus.Consumed;
            return action.Snapshot();
        }
    }

    /// <summary>Settles a consumed action after execution finishes.</summary>
    public void Settle(string id, string outcome, ComputerUseExecutionState? executionState = null, int? exitCode = null, string? error = null)
    {
        lock (_gate)
        {
            if (!_actions.TryGetValue(id, out var action) || action.Status != ComputerUseActionStatus.Consumed || action.Settlement is not null)
            {
                throw new InvalidOperationException($"Pending action '{id}' must be consumed and unsettled before settlement.");
            }

            action.Settlement = new ComputerUseActionSettlement(
                outcome,
                executionState ?? (outcome == "success" ? ComputerUseExecutionState.Executed : exitCode.HasValue ? ComputerUseExecutionState.Executed : ComputerUseExecutionState.Unknown),
                exitCode,
                error,
                _nowUnixMs());
        }
    }

    /// <summary>
    /// Cancels waiting actions of one source and turn. Other turns and
    /// committed executions keep their state.
    /// </summary>
    public int CancelInvocation(ComputerUseAttribution attribution, string? reason = null)
    {
        lock (_gate)
        {
            return CancelInvocationLocked(attribution, reason);
        }
    }

    private int CancelInvocationLocked(ComputerUseAttribution attribution, string? reason)
    {
        var now = _nowUnixMs();
        var count = 0;
        foreach (var entry in _requests.Values)
        {
            var record = entry.Record;
            if (record.SessionId == attribution.SessionId
                && string.Equals(record.TurnId, attribution.TurnId, StringComparison.Ordinal)
                && record.SenderId == attribution.SenderId)
            {
                record.Cancelled = true;
                try
                {
                    entry.Cancel.Cancel();
                }
                catch
                {
                    // Cancellation must not throw.
                }
            }
        }

        foreach (var action in _actions.Values)
        {
            if (action.Attribution.SessionId == attribution.SessionId
                && string.Equals(action.Attribution.TurnId, attribution.TurnId, StringComparison.Ordinal)
                && action.Attribution.SenderId == attribution.SenderId
                && (action.Status == ComputerUseActionStatus.Pending || action.Status == ComputerUseActionStatus.Approved))
            {
                action.Status = ComputerUseActionStatus.Cancelled;
                action.Settlement = new ComputerUseActionSettlement("failed", ComputerUseExecutionState.NotExecuted, null, reason ?? "Request or session was cancelled", now);
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Invalidates waiting approvals when their renderer is destroyed.
    /// In-flight work keeps its real settlement.
    /// </summary>
    public void CancelBySender(int senderId)
    {
        lock (_gate)
        {
            foreach (ComputerUseLane lane in Enum.GetValues<ComputerUseLane>())
            {
                var sessions = _grants.TryGetValue((lane, senderId), out var found) ? new List<string>(found.Keys) : new List<string>();
                foreach (var sessionId in sessions)
                {
                    ClearGrantLocked(lane, sessionId, senderId);
                }
            }

            foreach (var entry in _requests.Values)
            {
                if (entry.Record.SenderId == senderId)
                {
                    entry.Record.Cancelled = true;
                    try
                    {
                        entry.Cancel.Cancel();
                    }
                    catch
                    {
                    }
                }
            }

            foreach (var action in _actions.Values)
            {
                if (action.Attribution.SenderId == senderId
                    && (action.Status == ComputerUseActionStatus.Pending || action.Status == ComputerUseActionStatus.Approved))
                {
                    action.Status = ComputerUseActionStatus.Cancelled;
                    action.Settlement = new ComputerUseActionSettlement("failed", ComputerUseExecutionState.NotExecuted, null, "Source renderer closed", _nowUnixMs());
                }
            }
        }
    }

    /// <summary>Invalidates and cancels all active actions (host shutdown).</summary>
    public void InvalidateAll()
    {
        lock (_gate)
        {
            foreach (var key in new List<(ComputerUseLane, int)>(_grants.Keys))
            {
                foreach (var sessionId in new List<string>(_grants[key].Keys))
                {
                    ClearGrantLocked(key.Item1, sessionId, key.Item2);
                }
            }

            foreach (var entry in _requests.Values)
            {
                entry.Record.Cancelled = true;
                try
                {
                    entry.Cancel.Cancel();
                }
                catch
                {
                }
            }

            var now = _nowUnixMs();
            foreach (var action in _actions.Values)
            {
                if (action.Status == ComputerUseActionStatus.Pending || action.Status == ComputerUseActionStatus.Approved)
                {
                    action.Status = ComputerUseActionStatus.Cancelled;
                    action.Settlement = new ComputerUseActionSettlement("failed", ComputerUseExecutionState.NotExecuted, null, "Host runtime disposed or reset", now);
                }
            }
        }
    }
}
