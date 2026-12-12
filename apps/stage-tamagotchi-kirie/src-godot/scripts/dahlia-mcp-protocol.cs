using System.Text.Json.Nodes;

/// <summary>
/// Kirie's MCP wire helpers: qualified tool names, result shapes, paged
/// catalogs, and the Host-owned constants. Port of the transport-agnostic
/// parts of Electron's
/// <c>src/main/services/airi/mcp-servers/index.ts</c>
/// (<c>parseQualifiedToolName</c>, <c>normalizeCallToolResult</c>,
/// <c>failedBeforeDispatch</c>, the terminal_exec description) and
/// <c>client.ts</c> (<c>McpClient</c>'s paged <c>tools/list</c> walk), with
/// the shared constants from <c>@proj-airi/stage-shared/terminal-approval</c>.
/// </summary>
internal static class KirieMcpProtocol
{
    public const string ToolNameSeparator = "::";

    /// <summary>Server name reserved by Main for the bundled Terminal.</summary>
    public const string BundledTerminalServerName = "airi-terminal";

    /// <summary>Private requests on a Main-managed stdio connection. Never in the model catalog.</summary>
    public const string TerminalExecuteMethod = "airi/terminal/execute-prepared";

    public const string TerminalDiscardMethod = "airi/terminal/discard-prepared";

    /// <summary>Private Main-owned Computer Use approval methods. Public MCP callers cannot reach them.</summary>
    public const string ComputerUseApprovalExecuteMethod = "airi/computer-use/execute-prepared";

    public const string ComputerUseApprovalRejectMethod = "airi/computer-use/reject-prepared";

    public const string TerminalControlNonceEnv = "AIRI_HOST_TERMINAL_NONCE";
    public const string TerminalControlEnabledEnv = "AIRI_TRUSTED_TERMINAL";
    public const string ComputerUseControlNonceEnv = "AIRI_HOST_COMPUTER_USE_NONCE";
    public const string ComputerUseControlEnabledEnv = "AIRI_TRUSTED_COMPUTER_USE";
    public const string TerminalOriginMetaKey = "airi/terminal-origin";

    public const int McpRequestTimeoutMs = 10_000;
    public const int McpRequestMaxTotalTimeoutMs = 15_000;

    /// <summary>Portal consent plus runner and PipeWire stream startup. Mirrors <c>waylandCaptureTimeoutMs</c> in stage-shared.</summary>
    public const int WaylandCaptureTimeoutMs = 120_000;

    /// <summary>A Wayland display capture gets the consent window plus the ordinary request timeout.</summary>
    public const int WaylandMcpRequestTimeoutMs = WaylandCaptureTimeoutMs + McpRequestTimeoutMs;

    public const int McpTestStderrMaxChars = 16_000;

    /// <summary>
    /// Whether one call captures a Wayland display: <c>computer_observe</c>, or
    /// <c>computer_verify</c> with the <c>screenshot_ready</c> check. Only a
    /// bundled session on the <c>auv-wayland</c> executor pays the consent wait.
    /// </summary>
    public static bool IsWaylandCaptureCall(string serverName, string toolName, JsonObject? arguments, IReadOnlyDictionary<string, string>? env)
    {
        if (serverName != BundledTerminalServerName
            || env is null || !env.TryGetValue("COMPUTER_USE_EXECUTOR", out var executor) || executor != "auv-wayland")
        {
            return false;
        }

        if (toolName == "computer_observe")
        {
            return true;
        }

        return toolName == "computer_verify"
            && arguments is not null
            && arguments["check"]?.GetValue<string>() == "screenshot_ready";
    }

    /// <summary>The per-request timeout for one call: the Wayland capture window when the call captures, else the ordinary one.</summary>
    public static int CallTimeoutMs(string serverName, string toolName, JsonObject? arguments, IReadOnlyDictionary<string, string>? env)
    {
        return IsWaylandCaptureCall(serverName, toolName, arguments, env) ? WaylandMcpRequestTimeoutMs : McpRequestTimeoutMs;
    }

    /// <summary>Splits a qualified <c>server::tool</c> name. Throws when the name is not exact.</summary>
    public static (string ServerName, string ToolName) ParseQualifiedToolName(string name)
    {
        var separator = name.IndexOf(ToolNameSeparator, StringComparison.Ordinal);
        if (separator <= 0 || separator + ToolNameSeparator.Length >= name.Length)
            throw new InvalidOperationException($"invalid qualified tool name: {name}");
        return (name[..separator], name[(separator + ToolNameSeparator.Length)..]);
    }

    /// <summary>
    /// Keeps only the known tool-result fields, so a stray server field never
    /// reaches the renderer. Mirrors <c>normalizeCallToolResult</c>.
    /// </summary>
    public static JsonObject NormalizeCallToolResult(JsonObject result)
    {
        var normalized = new JsonObject();
        if (result["content"] is JsonArray content)
            normalized["content"] = content.DeepClone();
        if (result["structuredContent"] is JsonObject structured)
            normalized["structuredContent"] = structured.DeepClone();
        if (result["isError"]?.GetValue<bool>() is bool isError)
            normalized["isError"] = isError;
        if (result["toolResult"] is JsonNode toolResult)
            normalized["toolResult"] = toolResult.DeepClone();
        return normalized;
    }

    /// <summary>A call that never reached a server. The failure proves no effects.</summary>
    public static JsonObject FailedBeforeDispatchResult(string message)
    {
        return new JsonObject
        {
            ["dispatchOutcome"] = "failed_before_dispatch",
            ["isError"] = true,
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }),
        };
    }

    /// <summary>
    /// Walks every <c>tools/list</c> page, like <c>McpClient</c> does before the
    /// SDK installs its tool validation metadata. The whole walk shares one
    /// deadline; a page is fetched with the cursor the previous page returned.
    /// </summary>
    public static async Task<List<JsonObject>> CollectPagedToolsAsync(
        Func<string?, CancellationToken, Task<(List<JsonObject> Tools, string? NextCursor)>> getPage,
        CancellationToken cancellationToken)
    {
        var tools = new List<JsonObject>();
        string? cursor = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (page, next) = await getPage(cursor, cancellationToken);
            tools.AddRange(page);
            cursor = next;
        }
        while (cursor is not null);
        return tools;
    }

    /// <summary>
    /// The bundled Terminal's entrypoint description: the server's own line
    /// plus what Dahlia must know about its desktop scope. Other bundled
    /// tools keep the server's description untouched.
    /// </summary>
    public static string AugmentTerminalExecDescription(string? description, bool waylandCaptureOnly = false)
    {
        return string.Join(' ', new[]
        {
            description ?? "Run a command in a local Shell.",
            waylandCaptureOnly
                ? "On Wayland, computer_observe can return a display screenshot. The bundled backend does not send desktop input."
                : "The bundled MCP includes AUV desktop observation and input. Use it for visual work. Dahlia asks before each change unless Computer Use full mode is on for this conversation. Terminal permission is separate.",
            "Use confirmed facts to work toward the user’s goal.",
            "If evidence is incomplete, choose an observation that can resolve the gap.",
            "Verify the requested outcome before reporting completion.",
        });
    }

    /// <summary>
    /// The preparation-only answer for a Host-controlled call that needs a
    /// human decision first. Mirrors the manual branch of
    /// <c>bindTerminalApproval</c>: this response confirms preparation only,
    /// and the result arrives in a later Host notice.
    /// </summary>
    public static string PreparationText { get; } = string.Join(' ', new[]
    {
        "The Terminal command is awaiting approval in Dahlia.",
        "This response confirms preparation only.",
        "Wait for the Host notice before repeating this operation or acting on its result.",
        "The notice arrives in a new turn of this conversation.",
        "If all remaining work depends on this result, finish the current reply.",
        "An empty MCP pending list does not prove that the command did not execute.",
    });

    /// <summary>
    /// The one-line guidance a Turbo result carries next to its outcome, so a
    /// failed or unknown dispatch is never replayed blind. Mirrors
    /// <c>turboResult</c>'s guidance in <c>terminal-approval.ts</c>.
    /// </summary>
    public static string? TurboGuidance(string status, bool notDispatched, bool resultIsError)
    {
        if (status == "unknown")
            return "The Terminal result is unknown. Check current state before repeating any operation with the same effects.";
        if (status == "failed" && notDispatched)
            return "The Terminal command was refused before dispatch. No command ran.";
        if (status == "failed")
            return "The Terminal command failed. Earlier effects can remain. Check current state before retrying.";
        if (status is "cancelled" or "expired")
            return "The Terminal command did not run.";
        if (resultIsError)
            return null;
        return null;
    }
}

/// <summary>
/// The portable half of Electron's <c>terminal-approval.ts</c> and
/// <c>terminal-notice.ts</c>: validating a prepared Terminal snapshot and
/// matching a Host notice to its saved action. The decision UI, the action
/// manager, and the private commit/discard requests have no Kirie counterpart
/// yet, so approval-required calls answer preparation-only and never dispatch.
/// </summary>
internal static class KirieMcpTerminalApproval
{
    private static readonly HashSet<string> NoticeStatuses = new(StringComparer.Ordinal)
    {
        "executed", "failed", "rejected", "cancelled", "expired", "unknown",
    };

    /// <summary>
    /// Checks a <c>preparedTerminal</c> snapshot the way
    /// <c>terminalSnapshotSchema</c> does: every frozen spawn input must be
    /// present before Main opens a decision. Returns the error to tell the
    /// model, or null when the snapshot binds.
    /// </summary>
    public static string? ValidatePreparedTerminal(JsonObject? snapshot)
    {
        if (snapshot is null)
            return "The Terminal server did not return a prepared operation.";
        string? Missing(string field) => $"The prepared Terminal operation is missing {field}.";
        if (snapshot["protocol"]?.GetValue<string>() != "airi-terminal-approval/1")
            return "The prepared Terminal operation is not a Terminal approval snapshot.";
        foreach (var field in new[] { "preparedId", "requestId", "toolCallId", "command", "shell", "effectiveCwd" })
        {
            if (string.IsNullOrEmpty(snapshot[field]?.GetValue<string>()))
                return Missing(field);
        }

        if (snapshot["argv"] is not JsonArray argv || argv.Any(argument => argument?.GetValue<string>() is null))
            return Missing("argv");
        if (snapshot["cwdSource"]?.GetValue<string>() is not ("argument" or "runner-state"))
            return Missing("cwdSource");
        if (snapshot["timeoutMs"]?.GetValue<long>() is not long timeout || timeout < 1)
            return Missing("timeoutMs");
        if (snapshot["executorPid"]?.GetValue<long>() is not long pid || pid < 1)
            return Missing("executorPid");
        if (snapshot["executorPlatform"]?.GetValue<string>() is null)
            return Missing("executorPlatform");
        if (snapshot["executorCwd"]?.GetValue<string>() is null)
            return Missing("executorCwd");
        if (snapshot["detached"]?.GetValue<bool>() is null)
            return Missing("detached");
        if (snapshot["windowsHide"]?.GetValue<bool>() is null)
            return Missing("windowsHide");
        return null;
    }

    /// <summary>
    /// Matches one Host notice against its saved action, like
    /// <c>deliverTerminalNotice</c>: a notice carries no approval for another
    /// operation. Returns the mismatch to report, or null when it binds.
    /// </summary>
    public static string? ValidateNoticeMatches(
        string actionId,
        string requestId,
        string sessionId,
        string turnId,
        string toolCallId,
        string command,
        string effectiveCwd,
        JsonObject notice)
    {
        if (notice["actionId"]?.GetValue<string>() != actionId)
            return "The Terminal notice does not match its saved Host action.";
        if (notice["requestId"]?.GetValue<string>() != requestId
            || notice["sessionId"]?.GetValue<string>() != sessionId
            || notice["turnId"]?.GetValue<string>() != turnId
            || notice["toolCallId"]?.GetValue<string>() != toolCallId
            || notice["command"]?.GetValue<string>() != command
            || notice["effectiveCwd"]?.GetValue<string>() != effectiveCwd)
            return "The Terminal notice does not match its saved Host action.";
        if (notice["status"]?.GetValue<string>() is not string status || !NoticeStatuses.Contains(status))
            return "The Terminal notice has an unknown status.";
        return null;
    }

    /// <summary>
    /// The fail-safe answer for an approval-required call on a Host-controlled
    /// server: preparation is confirmed, nothing is dispatched, and the Kirie
    /// host (which has no approval UI yet) says so plainly.
    /// </summary>
    public static ElectronMcpCallToolResultPayload PreparationRequiredResult()
    {
        return new ElectronMcpCallToolResultPayload(
            new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = KirieMcpProtocol.PreparationText + " The Kirie host has no approval UI yet, so the prepared operation was not dispatched.",
            }),
            new JsonObject { ["status"] = "approval_required", ["approval"] = "manual" },
            null,
            false,
            null);
    }
}
