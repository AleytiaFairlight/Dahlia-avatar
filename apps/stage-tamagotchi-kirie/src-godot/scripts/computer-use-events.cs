using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;

/// <summary>
/// Eventa payloads for the computer-use agent runtime. Mirrors the shared
/// contracts in <c>src/shared/eventa/computer-use.ts</c>
/// (<c>computerUseRun</c>, <c>computerUseReadImage</c>,
/// <c>computerUsePreviewImage</c>, <c>computerUseCancel</c>) and the
/// terminal-approval subset the approval flow needs
/// (<c>chatRequestRegister</c>, <c>chatRequestFinish</c>,
/// <c>chatRequestCancel</c>, <c>sessionApprovalGrant</c>,
/// <c>sessionApprovalGrantPreview</c>, <c>sessionApprovalGrantDetails</c>),
/// plus the in-chat host approvals (<c>hostApprovalList</c>,
/// <c>hostApprovalDecide</c>, and the presented/settled/reveal events) that
/// replaced Electron's separate terminal-approval window.
///
/// Kirie differences:
/// - Attribution carries the host's single local renderer connection id
///   (<see cref="ComputerUseAttribution"/>) instead of an Electron
///   <c>WebContents</c> id observed on the IPC event.
/// - The grant answers are one record shape (<c>Mode</c> or
///   <c>UnavailableReason</c>, <c>Ok</c> false) instead of a TS union, so
///   they have one JSON serialization. Steady-state results run through the
///   same records.
/// - One approval view record carries both kinds (<c>kind</c> discriminant)
///   instead of the TS union of the terminal and confirmation views.
/// </summary>
internal sealed record ComputerUseRunPayload(
    List<string> Argv,
    string? ActionId,
    ComputerUseAttributionPayload? Attribution);

internal sealed record ComputerUseAttributionPayload(
    string SessionId,
    string? TurnId,
    string? ToolCallId);

internal sealed record ComputerUseReadImagePayload(
    string Path,
    ComputerUseAttributionPayload? Attribution);

internal sealed record ComputerUsePreviewImagePayload(string Path);

internal sealed record ComputerUseCancelPayload(
    ComputerUseAttributionPayload Attribution,
    string? Reason);

internal sealed record ComputerUseCancelResult(int Cancelled);

internal sealed record ComputerUseRegisterRequestPayload(
    string SessionId,
    string? TurnId,
    string? ToolCallId,
    string? Text = null);

internal sealed record ComputerUseRegisterRequestResult(string? RequestId);

internal sealed record ComputerUseRequestIdPayload(string RequestId);

internal sealed record ComputerUseSessionGrantPayload(
    string SessionId,
    string Lane,
    string? Mode,
    string? Token = null);

internal sealed record ComputerUseSessionGrantResult(
    bool Ok,
    string? Mode,
    string? UnavailableReason);

/// <summary>The mode whose consent a chat menu shows. Mirrors the preview input.</summary>
internal sealed record ComputerUseSessionGrantPreviewPayload(
    string SessionId,
    string Lane,
    string Mode);

/// <summary>
/// The frozen scope a consent shows, with its token. Mirrors
/// <c>ApprovalGrantPreview</c> as one record shape.
/// </summary>
internal sealed record ComputerUseSessionGrantPreviewResult(
    bool Ok,
    string? Token,
    string? WorkspaceRoot,
    string? AppName,
    string? UnavailableReason);

internal sealed record ComputerUseSessionGrantDetailsPayload(
    string SessionId,
    string Lane);

/// <summary>One lane grant as the chat menu reads it. Mirrors <c>ApprovalGrantDetails</c>.</summary>
internal sealed record ComputerUseSessionGrantDetailsResult(
    bool Ok,
    string Mode,
    long? ExpiresAt,
    string? WorkspaceRoot,
    string? AppName);

/// <summary>
/// The submission a terminal approval card shows under its command. Mirrors
/// <c>approvalSubmissionSchema</c> (the chat request plus the sender id).
/// </summary>
internal sealed record ComputerUseApprovalSubmissionPayload(
    string SessionId,
    string? TurnId,
    string Text,
    int SenderWebContentsId);

/// <summary>
/// One action that waits for the owner in the chat. Mirrors
/// <c>TerminalApprovalView</c>: <c>kind</c> is <c>terminal</c> (with
/// <c>expiresAt</c>, <c>serverName</c>, <c>snapshot</c>, and <c>submission</c>)
/// or <c>confirmation</c> (with <c>summary</c> and routing labels); the unused
/// side stays null and is dropped by the adapter.
/// </summary>
internal sealed record ComputerUseHostApprovalViewPayload(
    string Kind,
    string ActionId,
    long? ExpiresAt,
    string? ServerName,
    ComputerUseTerminalSnapshot? Snapshot,
    ComputerUseApprovalSubmissionPayload? Submission,
    string? Summary,
    string? SessionId,
    string? TurnId,
    string? ToolCallId,
    string? ToolName);

/// <summary>The owner decided on a card. Mirrors the <c>hostApprovalDecide</c> input.</summary>
internal sealed record ComputerUseHostApprovalDecidePayload(string ActionId, bool Approved);

/// <summary>
/// How a waited action ended: <c>approved</c>, <c>rejected</c>, or <c>closed</c>
/// (ended before a decision, for example on expiry). Mirrors
/// <c>hostApprovalSettled</c>.
/// </summary>
internal sealed record ComputerUseHostApprovalSettledPayload(string ActionId, string Outcome);

/// <summary>The owner opened the notification of an action, so the chat shows its card.</summary>
internal sealed record ComputerUseHostApprovalRevealPayload(string ActionId);

/// <summary>Native confirmation dialog content for one approval. Mirrors <c>ApprovalPrompt</c>.</summary>
internal sealed record ComputerUseApprovalPrompt(
    string Title,
    string Detail,
    string CancelLabel,
    string AllowLabel,
    string SessionId,
    string? TurnId,
    string? ToolCallId,
    string? ServerName,
    string? ToolName);

/// <summary>One computer-use approval presented to the user.</summary>
internal sealed record ComputerUseApprovalRequest(
    string ActionId,
    string RequestId,
    ComputerUseAttribution Attribution,
    string ServerName,
    string ToolName,
    string Summary);

/// <summary>What the host can see of the foreground app for Auto scoping.</summary>
internal sealed record ComputerUseForegroundApp(string AppName, string? WindowTitle);

internal static class ComputerUseEvents
{
    public static readonly InvokeEventDefinition<ComputerUseResult, ComputerUseRunPayload> Run =
        new("eventa:invoke:computer-use:run");

    public static readonly InvokeEventDefinition<string, ComputerUseReadImagePayload> ReadImage =
        new("eventa:invoke:computer-use:read-image");

    public static readonly InvokeEventDefinition<string, ComputerUsePreviewImagePayload> PreviewImage =
        new("eventa:invoke:computer-use:preview-image");

    public static readonly InvokeEventDefinition<ComputerUseCancelResult, ComputerUseCancelPayload> Cancel =
        new("eventa:invoke:computer-use:cancel");

    public static readonly InvokeEventDefinition<ComputerUseRegisterRequestResult, ComputerUseRegisterRequestPayload> ChatRequestRegister =
        new("eventa:invoke:chat-request:register");

    public static readonly InvokeEventDefinition<EmptyPayload, ComputerUseRequestIdPayload> ChatRequestFinish =
        new("eventa:invoke:chat-request:finish");

    public static readonly InvokeEventDefinition<EmptyPayload, ComputerUseRequestIdPayload> ChatRequestCancel =
        new("eventa:invoke:chat-request:cancel");

    public static readonly InvokeEventDefinition<ComputerUseSessionGrantResult, ComputerUseSessionGrantPayload> SessionApprovalGrant =
        new("eventa:invoke:terminal-approval:session-grant");

    public static readonly InvokeEventDefinition<ComputerUseSessionGrantPreviewResult, ComputerUseSessionGrantPreviewPayload> SessionApprovalGrantPreview =
        new("eventa:invoke:terminal-approval:session-grant-preview");

    public static readonly InvokeEventDefinition<ComputerUseSessionGrantDetailsResult, ComputerUseSessionGrantDetailsPayload> SessionApprovalGrantDetails =
        new("eventa:invoke:terminal-approval:session-grant-details");

    public static readonly InvokeEventDefinition<List<ComputerUseHostApprovalViewPayload>, EmptyPayload> HostApprovalList =
        new("eventa:invoke:host-approval:list");

    public static readonly InvokeEventDefinition<EmptyPayload, ComputerUseHostApprovalDecidePayload> HostApprovalDecide =
        new("eventa:invoke:host-approval:decide");

    public static readonly EventDefinition<ComputerUseHostApprovalViewPayload> HostApprovalPresented =
        new("eventa:event:host-approval:presented");

    public static readonly EventDefinition<ComputerUseHostApprovalSettledPayload> HostApprovalSettled =
        new("eventa:event:host-approval:settled");

    public static readonly EventDefinition<ComputerUseHostApprovalRevealPayload> HostApprovalReveal =
        new("eventa:event:host-approval:reveal");

    /// <summary>
    /// The Eventa ids, mirroring <c>src-web/src/shared/eventa/</c>. The C#
    /// and TypeScript tests assert these stay in sync.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EventIds = new Dictionary<string, string>
    {
        ["computer-use-run"] = "eventa:invoke:computer-use:run",
        ["computer-use-read-image"] = "eventa:invoke:computer-use:read-image",
        ["computer-use-preview-image"] = "eventa:invoke:computer-use:preview-image",
        ["computer-use-cancel"] = "eventa:invoke:computer-use:cancel",
        ["chat-request-register"] = "eventa:invoke:chat-request:register",
        ["chat-request-finish"] = "eventa:invoke:chat-request:finish",
        ["chat-request-cancel"] = "eventa:invoke:chat-request:cancel",
        ["session-grant"] = "eventa:invoke:terminal-approval:session-grant",
        ["session-grant-preview"] = "eventa:invoke:terminal-approval:session-grant-preview",
        ["session-grant-details"] = "eventa:invoke:terminal-approval:session-grant-details",
        ["host-approval-list"] = "eventa:invoke:host-approval:list",
        ["host-approval-decide"] = "eventa:invoke:host-approval:decide",
        ["host-approval-presented"] = "eventa:event:host-approval:presented",
        ["host-approval-settled"] = "eventa:event:host-approval:settled",
        ["host-approval-reveal"] = "eventa:event:host-approval:reveal",
    };
}

internal static class ComputerUseEventRegistration
{
    /// <summary>
    /// Registers the computer-use invoke payloads. The coordinator calls
    /// this inside the <c>KirieEventaJsonRegistry</c> chain in
    /// <c>Main._Ready</c>; it needs no existing contracts file changed.
    /// </summary>
    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                ComputerUseEvents.Run,
                ComputerUseJsonContext.Default.ComputerUseResult,
                ComputerUseJsonContext.Default.ComputerUseRunPayload)
            .RegisterInvoke(
                ComputerUseEvents.ReadImage,
                ComputerUseJsonContext.Default.String,
                ComputerUseJsonContext.Default.ComputerUseReadImagePayload)
            .RegisterInvoke(
                ComputerUseEvents.PreviewImage,
                ComputerUseJsonContext.Default.String,
                ComputerUseJsonContext.Default.ComputerUsePreviewImagePayload)
            .RegisterInvoke(
                ComputerUseEvents.Cancel,
                ComputerUseJsonContext.Default.ComputerUseCancelResult,
                ComputerUseJsonContext.Default.ComputerUseCancelPayload)
            .RegisterInvoke(
                ComputerUseEvents.ChatRequestRegister,
                ComputerUseJsonContext.Default.ComputerUseRegisterRequestResult,
                ComputerUseJsonContext.Default.ComputerUseRegisterRequestPayload)
            .RegisterInvoke(
                ComputerUseEvents.ChatRequestFinish,
                ComputerUseJsonContext.Default.EmptyPayload,
                ComputerUseJsonContext.Default.ComputerUseRequestIdPayload)
            .RegisterInvoke(
                ComputerUseEvents.ChatRequestCancel,
                ComputerUseJsonContext.Default.EmptyPayload,
                ComputerUseJsonContext.Default.ComputerUseRequestIdPayload)
            .RegisterInvoke(
                ComputerUseEvents.SessionApprovalGrant,
                ComputerUseJsonContext.Default.ComputerUseSessionGrantResult,
                ComputerUseJsonContext.Default.ComputerUseSessionGrantPayload)
            .RegisterInvoke(
                ComputerUseEvents.SessionApprovalGrantPreview,
                ComputerUseJsonContext.Default.ComputerUseSessionGrantPreviewResult,
                ComputerUseJsonContext.Default.ComputerUseSessionGrantPreviewPayload)
            .RegisterInvoke(
                ComputerUseEvents.SessionApprovalGrantDetails,
                ComputerUseJsonContext.Default.ComputerUseSessionGrantDetailsResult,
                ComputerUseJsonContext.Default.ComputerUseSessionGrantDetailsPayload)
            .RegisterInvoke(
                ComputerUseEvents.HostApprovalList,
                ComputerUseJsonContext.Default.ListComputerUseHostApprovalViewPayload,
                ComputerUseJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                ComputerUseEvents.HostApprovalDecide,
                ComputerUseJsonContext.Default.EmptyPayload,
                ComputerUseJsonContext.Default.ComputerUseHostApprovalDecidePayload)
            .RegisterEvent(
                ComputerUseEvents.HostApprovalPresented,
                ComputerUseJsonContext.Default.ComputerUseHostApprovalViewPayload)
            .RegisterEvent(
                ComputerUseEvents.HostApprovalSettled,
                ComputerUseJsonContext.Default.ComputerUseHostApprovalSettledPayload)
            .RegisterEvent(
                ComputerUseEvents.HostApprovalReveal,
                ComputerUseJsonContext.Default.ComputerUseHostApprovalRevealPayload);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ComputerUseResult))]
[JsonSerializable(typeof(ComputerUseRunPayload))]
[JsonSerializable(typeof(ComputerUseAttributionPayload))]
[JsonSerializable(typeof(ComputerUseAttribution))]
[JsonSerializable(typeof(ComputerUseReadImagePayload))]
[JsonSerializable(typeof(ComputerUsePreviewImagePayload))]
[JsonSerializable(typeof(ComputerUseCancelPayload))]
[JsonSerializable(typeof(ComputerUseCancelResult))]
[JsonSerializable(typeof(ComputerUseRegisterRequestPayload))]
[JsonSerializable(typeof(ComputerUseRegisterRequestResult))]
[JsonSerializable(typeof(ComputerUseRequestIdPayload))]
[JsonSerializable(typeof(ComputerUseSessionGrantPayload))]
[JsonSerializable(typeof(ComputerUseSessionGrantResult))]
[JsonSerializable(typeof(ComputerUseSessionGrantPreviewPayload))]
[JsonSerializable(typeof(ComputerUseSessionGrantPreviewResult))]
[JsonSerializable(typeof(ComputerUseSessionGrantDetailsPayload))]
[JsonSerializable(typeof(ComputerUseSessionGrantDetailsResult))]
[JsonSerializable(typeof(ComputerUseApprovalSubmissionPayload))]
[JsonSerializable(typeof(ComputerUseHostApprovalViewPayload))]
[JsonSerializable(typeof(List<ComputerUseHostApprovalViewPayload>))]
[JsonSerializable(typeof(ComputerUseHostApprovalDecidePayload))]
[JsonSerializable(typeof(ComputerUseHostApprovalSettledPayload))]
[JsonSerializable(typeof(ComputerUseHostApprovalRevealPayload))]
[JsonSerializable(typeof(ComputerUseTerminalSnapshot))]
[JsonSerializable(typeof(ComputerUseApprovalPrompt))]
[JsonSerializable(typeof(ComputerUseApprovalRequest))]
[JsonSerializable(typeof(ComputerUseForegroundApp))]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<string>))]
internal sealed partial class ComputerUseJsonContext : JsonSerializerContext;
