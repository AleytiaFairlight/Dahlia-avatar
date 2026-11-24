/// <summary>
/// Kirie's MCP tool exposure policy: which discovered tools the model may
/// call directly, and which stay hidden. Port of Electron's
/// <c>src/main/services/airi/mcp-servers/tool-exposure.ts</c>
/// (<c>defaultBundledToolExposure</c>) plus the host policy in
/// <c>index.ts</c> (<c>defaultExposureOf</c>, <c>exposureOf</c>).
///
/// The bundled Terminal keeps its stable Agent entrypoints direct; every
/// other bundled tool stays out of the model catalog (Host-owned
/// <c>disabled</c> is final). External servers can never mark themselves
/// direct: without a Host override they are router-only, and a user override
/// can only turn them off.
/// </summary>
internal static class KirieMcpToolExposure
{
    public const string Disabled = "disabled";
    public const string Direct = "direct";
    public const string RouterOnly = "router-only";

    private static readonly HashSet<string> DirectAgentTools = new(StringComparer.Ordinal)
    {
        "computer_observe", "computer_act", "computer_verify", "terminal_exec",
    };

    /// <summary>Classifies bundled MCP tools before user overrides are applied.</summary>
    public static string DefaultBundledToolExposure(string toolName)
    {
        return DirectAgentTools.Contains(toolName) ? Direct : Disabled;
    }

    /// <summary>
    /// The Host policy that applies when the user has not overridden the tool.
    /// Reporting it separately lets the settings page tell a Host-owned
    /// <c>disabled</c> (final) from a <c>disabled</c> the user chose (reversible).
    /// </summary>
    public static string DefaultExposureOf(string serverName, string toolName)
    {
        return serverName == KirieMcpProtocol.BundledTerminalServerName
            ? DefaultBundledToolExposure(toolName)
            : RouterOnly;
    }

    /// <summary>
    /// The effective exposure of one discovered tool. <paramref name="configuredOverride"/>
    /// is the user's <c>toolExposure</c> entry for the qualified server::tool
    /// name, if any. Nonces prove the server is Host-controlled (started by
    /// this manager with the trust flags); without them a <c>direct</c>
    /// bundled tool is only router-visible.
    /// </summary>
    public static string ExposureOf(
        string serverName,
        string toolName,
        string? configuredOverride,
        bool hasTerminalNonce,
        bool hasComputerUseNonce)
    {
        var defaultPolicy = DefaultExposureOf(serverName, toolName);
        string policy;
        if (defaultPolicy == Disabled)
        {
            policy = Disabled;
        }
        else if (serverName == KirieMcpProtocol.BundledTerminalServerName)
        {
            policy = configuredOverride ?? defaultPolicy;
        }
        else
        {
            policy = configuredOverride == Disabled ? Disabled : RouterOnly;
        }

        if (policy != Direct)
            return policy;
        if (serverName != KirieMcpProtocol.BundledTerminalServerName)
            return Direct;
        if ((toolName == "terminal_exec" && hasTerminalNonce) || hasComputerUseNonce)
            return Direct;
        return RouterOnly;
    }
}
