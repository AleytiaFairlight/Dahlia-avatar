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
/// <c>chatRequestCancel</c>, <c>sessionApprovalGrant</c>).
///
/// Kirie differences:
/// - Attribution carries the host's single local renderer connection id
///   (<see cref="ComputerUseAttribution"/>) instead of an Electron
///   <c>WebContents</c> id observed on the IPC event.
/// - The grant answer is one record shape (<c>Mode</c> or
///   <c>UnavailableReason</c>) instead of a TS union, so it has one JSON
///   serialization.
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
    string? ToolCallId);

internal sealed record ComputerUseRegisterRequestResult(string? RequestId);

internal sealed record ComputerUseRequestIdPayload(string RequestId);

internal sealed record ComputerUseSessionGrantPayload(
    string SessionId,
    string Lane,
    string? Mode);

internal sealed record ComputerUseSessionGrantResult(
    bool Ok,
    string? Mode,
    string? UnavailableReason);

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
                ComputerUseJsonContext.Default.ComputerUseSessionGrantPayload);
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
[JsonSerializable(typeof(ComputerUseApprovalPrompt))]
[JsonSerializable(typeof(ComputerUseApprovalRequest))]
[JsonSerializable(typeof(ComputerUseForegroundApp))]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<string>))]
internal sealed partial class ComputerUseJsonContext : JsonSerializerContext;
