using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;

/// <summary>
/// Terminal-approval window lifecycle: the pending approvals the host shows,
/// and the decisions the page reports.
/// Port of Electron's <c>windows/terminal-approval/index.ts</c> presentation
/// plumbing (the request-window <c>open</c>/<c>page-mounted</c>/
/// <c>page-unmounted</c>/<c>action</c> contract from
/// <c>createRequestWindowEventa('terminal-approval')</c>), without the action
/// manager: authority over approvals stays with the caller that presents a
/// view (the MCP/computer-use host), this coordinator only holds what the
/// page needs to render and settle. No engine calls; safe under the test
/// harness.
/// </summary>
internal sealed record KirieTerminalApprovalPending(string Id, string? Type, JsonObject? Payload);

internal sealed record KirieTerminalApprovalDecision(string Id, string Action);

internal sealed class KirieTerminalApprovalWindowCoordinator
{
    private readonly Dictionary<string, KirieTerminalApprovalPending> _pending = new(StringComparer.Ordinal);
    private readonly List<KirieTerminalApprovalDecision> _decisions = [];

    public IReadOnlyList<KirieTerminalApprovalDecision> Decisions => _decisions;

    public int PendingCount => _pending.Count;

    /// <summary>
    /// Opens the window for a pending approval. An empty id gets a fresh one,
    /// like the notice host. Reopening an id replaces its payload, and the
    /// replaced decision can never arrive, like Electron's confirmation note.
    /// </summary>
    public KirieTerminalApprovalPending Open(string? id, string? type, JsonObject? payload)
    {
        var key = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString("N") : id;
        var pending = new KirieTerminalApprovalPending(key, type, payload);
        _pending[key] = pending;
        return pending;
    }

    /// <summary>
    /// Answers the mounting page: the pending approval for its id, or the
    /// single pending approval when it asks without one. Stays stored until
    /// the page decides or unmounts, so a reload reads it again.
    /// </summary>
    public KirieTerminalApprovalPending? PageMounted(string? id)
    {
        if (!string.IsNullOrEmpty(id))
        {
            return _pending.TryGetValue(id, out var match) ? match : null;
        }

        return _pending.Count == 1 ? _pending.Values.Single() : null;
    }

    public void PageUnmounted(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        _pending.Remove(id);
    }

    /// <summary>
    /// Records the page decision and drops the pending approval, so a second
    /// decision for the same action never settles twice. Returns false for an
    /// unknown or already settled id, like a closed Electron presentation.
    /// </summary>
    public bool Decide(string id, string action)
    {
        if (!_pending.Remove(id))
        {
            return false;
        }

        _decisions.Add(new KirieTerminalApprovalDecision(id, action));
        return true;
    }
}

internal sealed record KirieTerminalApprovalOpenPayload(string? Id, string Route, string? Type, JsonObject? Payload);

internal sealed record KirieTerminalApprovalPagePayload(string? Id);

internal sealed record KirieTerminalApprovalActionPayload(string Id, string Action);

internal static class KirieTerminalApprovalWindowEvents
{
    public static readonly InvokeEventDefinition<bool, KirieTerminalApprovalOpenPayload> OpenWindow =
        new("eventa:invoke:open:electron:windows:terminal-approval");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieTerminalApprovalActionPayload> WindowAction =
        new("eventa:invoke:action:electron:windows:terminal-approval");

    public static readonly InvokeEventDefinition<KirieTerminalApprovalPending?, KirieTerminalApprovalPagePayload> PageMounted =
        new("eventa:invoke:page-mounted:electron:windows:terminal-approval");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieTerminalApprovalPagePayload> PageUnmounted =
        new("eventa:invoke:page-unmounted:electron:windows:terminal-approval");

    /// <summary>
    /// The Eventa ids, mirroring
    /// <c>src-web/src/shared/eventa/terminal-approval.ts</c>
    /// <c>terminalApprovalWindow</c>. The C# and TypeScript tests assert these
    /// stay in sync.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EventIds = new Dictionary<string, string>
    {
        ["open"] = "eventa:invoke:open:electron:windows:terminal-approval",
        ["action"] = "eventa:invoke:action:electron:windows:terminal-approval",
        ["page-mounted"] = "eventa:invoke:page-mounted:electron:windows:terminal-approval",
        ["page-unmounted"] = "eventa:invoke:page-unmounted:electron:windows:terminal-approval",
    };

    /// <summary>
    /// Registers the terminal-approval window payloads. The coordinator calls
    /// this inside the <c>KirieEventaJsonRegistry</c> chain in
    /// <c>Main._Ready</c>; it needs no existing contracts file changed.
    /// </summary>
    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                OpenWindow,
                KirieTerminalApprovalWindowJsonContext.Default.Boolean,
                KirieTerminalApprovalWindowJsonContext.Default.KirieTerminalApprovalOpenPayload)
            .RegisterInvoke(
                WindowAction,
                KirieTerminalApprovalWindowJsonContext.Default.EmptyPayload,
                KirieTerminalApprovalWindowJsonContext.Default.KirieTerminalApprovalActionPayload)
            .RegisterInvoke(
                PageMounted,
                KirieTerminalApprovalWindowJsonContext.Default.KirieTerminalApprovalPending,
                KirieTerminalApprovalWindowJsonContext.Default.KirieTerminalApprovalPagePayload)
            .RegisterInvoke(
                PageUnmounted,
                KirieTerminalApprovalWindowJsonContext.Default.EmptyPayload,
                KirieTerminalApprovalWindowJsonContext.Default.KirieTerminalApprovalPagePayload);
    }

    /// <summary>
    /// Answers the terminal-approval window channels from a coordinator the
    /// terminal-approval window manager owns. <paramref name="onOpened"/>
    /// shows the window for a stored pending approval, and
    /// <paramref name="onDecision"/> settles the caller's action authority
    /// and hides the window, mirroring Electron's
    /// <c>presentView</c> finish path. Unknown decisions fail closed with an
    /// error, like a decision for a closed Electron presentation.
    /// </summary>
    public static IDisposable Attach(
        IEventContext context,
        KirieTerminalApprovalWindowCoordinator coordinator,
        Action<KirieTerminalApprovalPending>? onOpened = null,
        Action<KirieTerminalApprovalDecision>? onDecision = null)
    {
        return new DisposableGroup(
            context.RegisterInvokeHandler(
                OpenWindow,
                (KirieTerminalApprovalOpenPayload payload, CancellationToken _) =>
                {
                    var pending = coordinator.Open(payload.Id, payload.Type, payload.Payload);
                    onOpened?.Invoke(pending);
                    return Task.FromResult(true);
                }),
            context.RegisterInvokeHandler(
                WindowAction,
                (KirieTerminalApprovalActionPayload payload, CancellationToken _) =>
                {
                    if (!coordinator.Decide(payload.Id, payload.Action))
                    {
                        throw new InvalidOperationException($"No pending terminal approval \"{payload.Id}\".");
                    }

                    onDecision?.Invoke(new KirieTerminalApprovalDecision(payload.Id, payload.Action));
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                PageMounted,
                (KirieTerminalApprovalPagePayload payload, CancellationToken _) =>
                    Task.FromResult(coordinator.PageMounted(payload.Id))),
            context.RegisterInvokeHandler(
                PageUnmounted,
                (KirieTerminalApprovalPagePayload payload, CancellationToken _) =>
                {
                    coordinator.PageUnmounted(payload.Id);
                    return Task.FromResult(new EmptyPayload());
                }));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(KirieTerminalApprovalPending))]
[JsonSerializable(typeof(KirieTerminalApprovalOpenPayload))]
[JsonSerializable(typeof(KirieTerminalApprovalPagePayload))]
[JsonSerializable(typeof(KirieTerminalApprovalActionPayload))]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(bool))]
internal sealed partial class KirieTerminalApprovalWindowJsonContext : JsonSerializerContext;
