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
/// - The session-grant confirmation dialog reuses the injected
///   <c>PresentConfirmation</c> delegate instead of Electron windows.
/// - Lifecycle cleanup (app quit) maps to disposal.
/// </summary>
internal sealed class ComputerUseService : IDisposable
{
    private readonly ComputerUsePendingActionManager _actions;
    private readonly ComputerUseServiceOptions _options;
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
                var record = _actions.RegisterRequest(input.SessionId, input.TurnId, input.ToolCallId, _options.SenderId);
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

    private async Task<ComputerUseSessionGrantResult> GrantAsync(ComputerUseSessionGrantPayload input, CancellationToken cancellationToken)
    {
        var lane = ParseLane(input.Lane);
        if (string.IsNullOrWhiteSpace(input.SessionId) || input.SessionId.Contains('\0'))
        {
            throw new InvalidOperationException("A session grant requires a non-empty session id.");
        }

        var sessionId = input.SessionId.Trim();
        var current = _actions.GrantMode(lane, sessionId, _options.SenderId);
        if (input.Mode is null)
        {
            return new ComputerUseSessionGrantResult(true, ModeName(current), null);
        }

        var mode = input.Mode switch
        {
            "ask" => ComputerUseApprovalMode.Ask,
            "auto" => ComputerUseApprovalMode.Auto,
            "full" => ComputerUseApprovalMode.Full,
            _ => throw new InvalidOperationException($"Unknown approval mode '{input.Mode}'."),
        };

        if (mode == ComputerUseApprovalMode.Ask)
        {
            _actions.SetGrant(lane, sessionId, _options.SenderId, ComputerUseApprovalMode.Ask);
            return new ComputerUseSessionGrantResult(true, "ask", null);
        }

        if (current == mode)
        {
            return new ComputerUseSessionGrantResult(true, ModeName(mode), null);
        }

        string? workspaceRoot = null;
        string? frozenAppName = null;
        if (mode == ComputerUseApprovalMode.Auto && lane == ComputerUseLane.Terminal)
        {
            workspaceRoot = _options.ReadCommandWorkspace is not null ? await _options.ReadCommandWorkspace().ConfigureAwait(false) : null;
            if (string.IsNullOrEmpty(workspaceRoot))
            {
                return new ComputerUseSessionGrantResult(false, null, "workspace_unavailable");
            }
        }

        if (mode == ComputerUseApprovalMode.Auto && lane == ComputerUseLane.ComputerUse)
        {
            var foreground = _options.ReadForegroundApp is not null ? await _options.ReadForegroundApp().ConfigureAwait(false) : null;
            var appName = (foreground?.AppName ?? string.Empty).Trim();
            if (appName.Length == 0)
            {
                return new ComputerUseSessionGrantResult(false, null, "foreground_unavailable");
            }

            if (ComputerUseAutoPolicy.IsAutoGrantForegroundDenied(foreground!.AppName, foreground.WindowTitle))
            {
                return new ComputerUseSessionGrantResult(false, null, "foreground_denied");
            }

            frozenAppName = appName;
        }

        if (_options.PresentConfirmation is null)
        {
            return new ComputerUseSessionGrantResult(true, ModeName(current), null);
        }

        var confirmPrefix = lane == ComputerUseLane.Terminal ? "approval-command" : "approval-computer-use";
        var modeName = mode == ComputerUseApprovalMode.Auto ? "auto" : "full";
        var approved = await _options.PresentConfirmation(
            new ComputerUseApprovalPrompt(
                $"tamagotchi.stage.chat-window.computer-tools.{confirmPrefix}-{modeName}-confirm",
                mode == ComputerUseApprovalMode.Auto && lane == ComputerUseLane.Terminal
                    ? $"tamagotchi.stage.chat-window.computer-tools.{confirmPrefix}-auto-scope: {workspaceRoot}"
                    : mode == ComputerUseApprovalMode.Auto && lane == ComputerUseLane.ComputerUse
                        ? $"tamagotchi.stage.chat-window.computer-tools.{confirmPrefix}-auto-scope: {frozenAppName}"
                        : $"tamagotchi.stage.chat-window.computer-tools.{confirmPrefix}-{modeName}-scope",
                "tamagotchi.stage.chat-window.computer-tools.cancel",
                $"tamagotchi.stage.chat-window.computer-tools.{confirmPrefix}-{modeName}-allow",
                sessionId, null, null, null, null),
            cancellationToken).ConfigureAwait(false);
        if (!approved || cancellationToken.IsCancellationRequested)
        {
            return new ComputerUseSessionGrantResult(true, ModeName(_actions.GrantMode(lane, sessionId, _options.SenderId)), null);
        }

        _actions.SetGrant(lane, sessionId, _options.SenderId, mode, workspaceRoot, frozenAppName);
        return new ComputerUseSessionGrantResult(true, ModeName(mode), null);
    }

    /// <summary>
    /// Presents one computer-use approval to the user. Returns false when
    /// the runtime, request, or confirmation is gone. Mirrors
    /// <c>presentComputerUse</c>.
    /// </summary>
    public async Task<bool> PresentComputerUseAsync(ComputerUseApprovalRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Attribution.SenderId != _options.SenderId)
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

        if (_options.PresentConfirmation is null)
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
        bool approved;
        try
        {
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
        catch
        {
            if (linked.Token.IsCancellationRequested)
            {
                return false;
            }

            throw;
        }

        return approved && !linked.Token.IsCancellationRequested && !_stopped;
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
