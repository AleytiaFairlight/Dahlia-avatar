using System.Text.Json.Nodes;
using Eventa;
using Godot;

/// <summary>
/// Answers the renderer's <c>electron:mcp:*</c> channels
/// (shared <c>eventa/index.ts</c>, used by the MCP tools store and by
/// Dahlia's remote tools) from Kirie's own MCP host
/// (<c>dahlia-mcp-manager.cs</c>): <c>list-tools</c> returns the live catalog
/// with Host exposure marks, and <c>call-tool</c> dispatches the exact tool
/// once. Calls that never reach a server fail closed with the same shape a
/// failed Electron tool call has.
///
/// Port of Electron's <c>src/main/services/airi/mcp-servers/index.ts</c>
/// handler wiring (<c>createMcpServersService</c>) for the two channels the
/// renderer contract already registers in <c>DahliaContracts.Register</c>.
/// The remaining settings channels (runtime status, config read/write,
/// apply-and-restart, test-server) live on <see cref="KirieMcpManager"/>
/// for a later wiring that can register their payloads.
/// </summary>
internal sealed record ElectronMcpToolDescriptorPayload(
    string ServerName,
    string Name,
    string ToolName,
    string? Description,
    JsonObject InputSchema,
    string? Exposure,
    string? DefaultExposure);

internal sealed record ElectronMcpCallToolRequestPayload(
    string Name,
    JsonObject? Arguments,
    string? RequestId,
    JsonObject? Attribution);

internal sealed record ElectronMcpCallToolResultPayload(
    JsonArray? Content,
    JsonObject? StructuredContent,
    JsonNode? ToolResult,
    bool? IsError,
    string? DispatchOutcome);

internal static class DahliaElectronMcpCompat
{
    public static readonly InvokeEventDefinition<List<ElectronMcpToolDescriptorPayload>, EmptyPayload> ListTools =
        new("eventa:invoke:electron:mcp:list-tools");

    public static readonly InvokeEventDefinition<ElectronMcpCallToolResultPayload, ElectronMcpCallToolRequestPayload> CallTool =
        new("eventa:invoke:electron:mcp:call-tool");

    /// <summary>
    /// A manager rooted at the host's user-data folder, where Electron keeps
    /// <c>mcp.json</c> (<c>app.getPath('userData')</c> there,
    /// <c>OS.GetUserDataDir()</c> here).
    /// </summary>
    public static KirieMcpManager CreateDefaultManager()
    {
        return new KirieMcpManager(KirieMcpStdioConnection.ConnectAsync, OS.GetUserDataDir(), DahliaLog.Write);
    }

    /// <summary>
    /// Answers the two MCP channels from an empty host: no servers run yet, so
    /// the catalog is empty and calls fail closed, until the coordinator
    /// starts the shared manager (see the wiring snippet in the port notes).
    /// </summary>
    public static IDisposable Attach(IEventContext context)
    {
        return Attach(context, CreateDefaultManager());
    }

    /// <summary>
    /// Answers the two MCP channels from a live manager. Discovery failures
    /// propagate like Electron's, so the model sees them as an error result
    /// instead of a silent empty catalog.
    /// </summary>
    public static IDisposable Attach(IEventContext context, KirieMcpManager manager)
    {
        var list = context.RegisterInvokeHandler(
            ListTools,
            async (EmptyPayload _, CancellationToken cancellationToken) =>
            {
                try
                {
                    return await manager.ListToolsAsync(null, cancellationToken);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw new InvalidOperationException($"MCP tool discovery failed: {error.Message}", error);
                }
            });
        var call = context.RegisterInvokeHandler(
            CallTool,
            async (ElectronMcpCallToolRequestPayload request, CancellationToken cancellationToken) =>
            {
                try
                {
                    return await manager.CallToolAsync(request.Name, request.Arguments, cancellationToken);
                }
                catch (Exception error) when (error is not InvalidOperationException and not OperationCanceledException)
                {
                    throw new InvalidOperationException(error.Message, error);
                }
            });
        return new DisposableGroup(list, call);
    }
}
