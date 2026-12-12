using Eventa;
using Godot;

/// <summary>
/// Options for <see cref="ComputerUseService"/>. The host owns the AUV
/// binary path and the artifact store; callers can never override them.
/// </summary>
internal sealed class ComputerUseServiceOptions
{
    /// <summary>Resolves the AUV executable on first dispatch.</summary>
    public required Func<string> BinaryPathProvider { get; init; }

    /// <summary>Artifact store root (screenshots, daemon state).</summary>
    public required string StoreRoot { get; init; }

    /// <summary>
    /// The host's single local renderer connection id. Kirie has one
    /// local renderer, so there is no per-window sender identity to
    /// observe; this constant binds every approval to it.
    /// </summary>
    public int SenderId { get; init; } = 1;

    /// <summary>Whether session attribution is required. Defaults to true (fail-closed).</summary>
    public bool RequireAttribution { get; init; } = true;

    /// <summary>
    /// Native confirmation dialog. Returns true when the user approves.
    /// </summary>
    public Func<ComputerUseApprovalPrompt, CancellationToken, Task<bool>>? PresentConfirmation { get; init; }

    /// <summary>Reads the command workspace for Command Auto scoping.</summary>
    public Func<Task<string?>>? ReadCommandWorkspace { get; init; }

    /// <summary>Reads the foreground app for Computer Use Auto scoping.</summary>
    public Func<Task<ComputerUseForegroundApp?>>? ReadForegroundApp { get; init; }

    /// <summary>
    /// Presents one in-chat host approval (a confirmation card's view) and
    /// returns the owner's decision. When set, it replaces the legacy native
    /// confirmation dialog; the Electron host passes its host-approvals
    /// <c>ask</c> here.
    /// </summary>
    public Func<ComputerUseHostApprovalViewPayload, CancellationToken, Task<bool>>? PresentHostApproval { get; init; }

    /// <summary>The shared waiting-approvals coordinator. Created from the action manager when omitted.</summary>
    public ComputerUseHostApprovals? HostApprovals { get; init; }

    /// <summary>Optional log sink. Defaults to <c>GD.Print</c>.</summary>
    public Action<string>? Logger { get; init; }
}

/// <summary>
/// Host-owned computer-use agent runtime for the Kirie host. Registers the
/// <c>eventa:invoke:computer-use:*</c> and
/// <c>eventa:invoke:chat-request:*</c> invokes, owns one
/// <see cref="ComputerUsePendingActionManager"/> and one lazily created
/// <see cref="ComputerUseRuntime"/>, and presents approval dialogs.
///
/// Port of Electron's <c>setupComputerUse</c> (index.ts) and
/// <c>setupChatRequests</c> (requests.ts).
///
/// Kirie differences:
/// - There is no Electron <c>WebContents</c> sender to verify: the single
///   local renderer is trusted by construction, and every approval binds
///   the configured <c>SenderId</c>. Renderer teardown maps to
///   <see cref="ComputerUseService.DisposeAsync"/> (host shutdown).
/// - Native observation stays fail-closed exactly like Electron: read-only
///   non-help commands and image reads/previews throw until a trusted
///   observation scope with window-lifecycle binding and capture provenance
///   exists. Help commands run through the runtime.
/// - Grant consents live in the chat menu: the host freezes the scope under
///   a preview token and grants only the mode the chat sends back (with its
///   token), so no confirmation dialog runs here. The injected legacy
///   <c>PresentConfirmation</c> delegate remains a fallback for a host that
///   has not wired the in-chat cards yet.
/// - Lifecycle cleanup (app quit) maps to disposal.
/// </summary>
internal sealed class ComputerUseService : IDisposable
{
    private readonly ComputerUsePendingActionManager _actions;
    private readonly ComputerUseServiceOptions _options;
    private readonly ComputerUseApprovalGrants _grants;
    private readonly ComputerUseHostApprovals _hostApprovals;
    private readonly List<IDisposable> _registrations = new();
    private ComputerUseRuntime? _runtime;
    private bool _stopped;
    private bool _disposed;
    private readonly Action<string> _log;

    public ComputerUseService(ComputerUsePendingActionManager? actions, ComputerUseServiceOptions options)
    {
        _actions = actions ?? new ComputerUsePendingActionManager();
        _options = options;
        _log = options.Logger ?? GD.Print;
        _grants = new ComputerUseApprovalGrants(
            _actions, () => options.SenderId, options.ReadCommandWorkspace, options.ReadForegroundApp);
        _hostApprovals = options.HostApprovals ?? new ComputerUseHostApprovals(_actions);
    }

    /// <summary>Registers every computer-use and chat-request invoke handler.</summary>
    public static ComputerUseService Attach(IEventContext context, ComputerUseServiceOptions options, ComputerUsePendingActionManager? actions = null)
    {
        var service = new ComputerUseService(actions, options);
        service.AttachTo(context);
        return service;
    }

    /// <summary>The pending-action store. Tests and the terminal approval queue share it.</summary>
    public ComputerUsePendingActionManager Actions => _actions;

    /// <summary>The waiting in-chat approvals. The MCP host presents prepared terminal actions through it.</summary>
    public ComputerUseHostApprovals HostApprovals => _hostApprovals;

    private void AttachTo(IEventContext context)
    {
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.Run,
            (ComputerUseRunPayload input, CancellationToken cancellationToken) => RunAsync(input, cancellationToken)));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.ReadImage,
            (ComputerUseReadImagePayload _, CancellationToken _) => Task.FromException<string>(
                new ComputerUseExecutionError(
                    "A trusted observation scope and capture provenance are required to read an image.",
                    ComputerUseExecutionState.NotExecuted))));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.PreviewImage,
            (ComputerUsePreviewImagePayload _, CancellationToken _) => Task.FromException<string>(
                new ComputerUseExecutionError(
                    "A trusted observation scope and capture provenance are required to preview an image.",
                    ComputerUseExecutionState.NotExecuted))));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.Cancel,
            (ComputerUseCancelPayload input, CancellationToken _) =>
            {
                var attribution = ComputerUseAttributionValidation.Validate(
                    input.Attribution.SessionId, input.Attribution.TurnId, input.Attribution.ToolCallId, _options.SenderId);
                if (attribution.TurnId is null)
                {
                    throw new InvalidOperationException("Cancelling computer use requires the original turn ID.");
                }

                return Task.FromResult(new ComputerUseCancelResult(_actions.CancelInvocation(attribution, input.Reason)));
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.ChatRequestRegister,
            (ComputerUseRegisterRequestPayload input, CancellationToken _) =>
            {
                var record = _actions.RegisterRequest(input.SessionId, input.TurnId, input.ToolCallId, _options.SenderId, input.Text);
                return Task.FromResult(new ComputerUseRegisterRequestResult(record.Id));
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.ChatRequestFinish,
            (ComputerUseRequestIdPayload input, CancellationToken _) =>
            {
                _actions.FinishRequest(input.RequestId, _options.SenderId);
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.ChatRequestCancel,
            (ComputerUseRequestIdPayload input, CancellationToken _) =>
            {
                _actions.CancelRequest(input.RequestId, _options.SenderId);
                return Task.FromResult(new EmptyPayload());
            }));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.SessionApprovalGrant,
            (ComputerUseSessionGrantPayload input, CancellationToken cancellationToken) => GrantAsync(input, cancellationToken)));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.SessionApprovalGrantPreview,
            (ComputerUseSessionGrantPreviewPayload input, CancellationToken cancellationToken) => PreviewGrantAsync(input, cancellationToken)));
        _registrations.Add(context.RegisterInvokeHandler(
            ComputerUseEvents.SessionApprovalGrantDetails,
            (ComputerUseSessionGrantDetailsPayload input, CancellationToken _) => Task.FromResult(GrantDetails(input))));
        // The attached context is the one surface by default; AttachHostApprovals widens it to every chat window.
        _registrations.Add(_hostApprovals.Attach(context, () => [context]));
    }

    /// <summary>
    /// Publishes the waiting approvals to every chat surface and the runtime,
    /// on top of the context this service attached to.
    /// </summary>
    public IDisposable AttachHostApprovals(IEventContext context, Func<IReadOnlyList<IEventContext>> surfaces)
    {
        return _hostApprovals.Attach(context, surfaces);
    }

    private ComputerUseRuntime GetRuntime()
    {
        if (_stopped)
        {
            throw new InvalidOperationException("Computer use has stopped.");
        }

        _runtime ??= new ComputerUseRuntime(new ComputerUseRuntimeOptions
        {
            BinaryPathProvider = _options.BinaryPathProvider,
            StoreRoot = _options.StoreRoot,
            ActionManager = _actions,
            RequireAttribution = _options.RequireAttribution,
        });
        return _runtime;
    }

    private Task<ComputerUseResult> RunAsync(ComputerUseRunPayload input, CancellationToken cancellationToken)
    {
        if (_stopped)
        {
            throw new InvalidOperationException("Computer use has stopped.");
        }

        var command = ComputerUseClassifier.Classify(input.Argv);
        // A trusted grant needs a capture contract that binds the expected
        // window lifetime. Reject every native observation before the queue
        // or daemon. Help never observes a window.
        if (command.Category == AuvCommandCategory.ReadOnly && !command.IsHelp)
        {
            throw new ComputerUseExecutionError(
                "A trusted observation scope is required. Native observation is unavailable until window lifecycle binding is supported.",
                ComputerUseExecutionState.NotExecuted, new List<string>(input.Argv).AsReadOnly());
        }

        var attribution = input.Attribution is not null
            ? ComputerUseAttributionValidation.Validate(input.Attribution.SessionId, input.Attribution.TurnId, input.Attribution.ToolCallId, _options.SenderId)
            : null;
        return GetRuntime().RunAsync(new ComputerUseRunInput(new List<string>(input.Argv), input.ActionId, attribution), _options.SenderId, cancellationToken);
    }

    private static ComputerUseLane ParseLane(string lane) => lane switch
    {
        "terminal" => ComputerUseLane.Terminal,
        "computer_use" => ComputerUseLane.ComputerUse,
        _ => throw new InvalidOperationException($"Unknown approval lane '{lane}'."),
    };

    private static string ModeName(ComputerUseApprovalMode mode) => mode switch
    {
        ComputerUseApprovalMode.Ask => "ask",
        ComputerUseApprovalMode.Auto => "auto",
        ComputerUseApprovalMode.Full => "full",
        _ => "ask",
    };

    private static string ValidSessionId(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Contains('\0'))
        {
            throw new InvalidOperationException("A session grant requires a non-empty session id.");
        }

        return sessionId.Trim();
    }

    private static ComputerUseApprovalMode ParseMode(string? mode) => mode switch
    {
        "ask" => ComputerUseApprovalMode.Ask,
        "auto" => ComputerUseApprovalMode.Auto,
        "full" => ComputerUseApprovalMode.Full,
        _ => throw new InvalidOperationException($"Unknown approval mode '{mode}'."),
    };

    private async Task<ComputerUseSessionGrantResult> GrantAsync(ComputerUseSessionGrantPayload input, CancellationToken cancellationToken)
    {
        var lane = ParseLane(input.Lane);
        var sessionId = ValidSessionId(input.SessionId);
        var mode = ParseMode(input.Mode);
        cancellationToken.ThrowIfCancellationRequested();
        return await _grants.GrantAsync(_options.SenderId, sessionId, lane, mode, input.Token).ConfigureAwait(false);
    }

    private async Task<ComputerUseSessionGrantPreviewResult> PreviewGrantAsync(ComputerUseSessionGrantPreviewPayload input, CancellationToken cancellationToken)
    {
        var lane = ParseLane(input.Lane);
        var sessionId = ValidSessionId(input.SessionId);
        var mode = ParseMode(input.Mode);
        if (mode == ComputerUseApprovalMode.Ask)
        {
            throw new InvalidOperationException("A grant preview names a wider mode ('auto' or 'full').");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await _grants.PreviewAsync(_options.SenderId, sessionId, lane, mode).ConfigureAwait(false);
    }

    private ComputerUseSessionGrantDetailsResult GrantDetails(ComputerUseSessionGrantDetailsPayload input)
    {
        var lane = ParseLane(input.Lane);
        var sessionId = ValidSessionId(input.SessionId);
        var details = _actions.GrantDetails(lane, sessionId, _options.SenderId);
        return new ComputerUseSessionGrantDetailsResult(
            true, ModeName(details.Mode), details.ExpiresAt, details.WorkspaceRoot, details.FrozenAppName);
    }

    /// <summary>
    /// Presents one computer-use approval to the user. Returns false when
    /// the runtime, request, or confirmation is gone. Mirrors
    /// <c>presentComputerUse</c>.
    /// </summary>
    public async Task<bool> PresentComputerUseAsync(ComputerUseApprovalRequest request, CancellationToken cancellationToken = default)
    {
        if (_stopped || _disposed || request.Attribution.SenderId != _options.SenderId)
        {
            return false;
        }

        try
        {
            _actions.ValidateRequest(request.RequestId, request.Attribution, allowClosed: true);
        }
        catch
        {
            return false;
        }

        CancellationToken approvalSignal;
        try
        {
            approvalSignal = _actions.RequestSignal(request.RequestId, request.Attribution);
        }
        catch
        {
            return false;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(approvalSignal, cancellationToken);
        var view = new ComputerUseHostApprovalViewPayload(
            "confirmation",
            request.ActionId,
            null,
            request.ServerName,
            null,
            null,
            request.Summary,
            request.Attribution.SessionId,
            request.Attribution.TurnId,
            request.Attribution.ToolCallId,
            request.ToolName);
        bool approved;
        try
        {
            if (_options.PresentHostApproval is not null)
            {
                approved = await _options.PresentHostApproval(view, linked.Token).ConfigureAwait(false);
            }
            else if (_options.PresentConfirmation is not null)
            {
                // Legacy native dialog, for a host that has not wired the in-chat cards yet.
                approved = await _options.PresentConfirmation(
                    new ComputerUseApprovalPrompt(
                        "tamagotchi.stage.chat-window.computer-tools.computer-use-confirm",
                        "tamagotchi.stage.chat-window.computer-tools.computer-use-scope\n\n" + request.Summary,
                        "tamagotchi.stage.chat-window.computer-tools.cancel",
                        "tamagotchi.stage.chat-window.computer-tools.computer-use-allow",
                        request.Attribution.SessionId,
                        request.Attribution.TurnId,
                        request.Attribution.ToolCallId,
                        request.ServerName,
                        request.ToolName),
                    linked.Token).ConfigureAwait(false);
            }
            else
            {
                approved = await _hostApprovals.AskAsync(view, signal: linked.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            if (linked.Token.IsCancellationRequested)
            {
                return false;
            }

            throw;
        }

        return approved && !linked.Token.IsCancellationRequested && !_stopped && !_disposed;
    }

    /// <summary>Stops new work, invalidates approvals, and waits for the daemon to exit.</summary>
    public async Task DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopped = true;
        _actions.InvalidateAll();
        if (_runtime is not null)
        {
            try
            {
                await _runtime.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                _log($"computer-use: shutdown failed: {error.Message}");
            }
        }

        foreach (var registration in _registrations)
        {
            try
            {
                registration.Dispose();
            }
            catch
            {
            }
        }

        _registrations.Clear();
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
    }
}
