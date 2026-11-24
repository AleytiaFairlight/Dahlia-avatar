using System.Text.Json.Nodes;
using Eventa;

/// <summary>
/// Compatibility answers for the renderer's <c>electron:server-channel:*</c>
/// channels (shared <c>eventa/index.ts</c>, used by the Connection settings
/// page and its QR pairing card). Port of Electron's
/// <c>src/main/services/airi/channel-server/index.ts</c>.
///
/// Config get/apply now runs the real normalize/persist/restart logic in
/// <see cref="DahliaServerChannelService"/> (an in-memory store here; Main
/// wires a persisted one, see the coordinator snippet), and QR pairing runs
/// the real host/URL/TLS checks, failing closed with Electron's own messages
/// when there is nothing to pair with (loopback bind, TLS off). The socket
/// accept loop itself is still deferred (see the service docs), like the MCP
/// manager and the files-MCP sidecar.
/// </summary>
internal sealed record ElectronServerChannelConfigPayload(
    JsonNode? TlsConfig,
    string Hostname,
    string AuthToken);

internal sealed record ElectronServerChannelApplyPayload(
    JsonNode? TlsConfig,
    string? Hostname,
    string? AuthToken);

internal sealed record ElectronServerChannelQrPayload(
    string Type,
    int Version,
    JsonArray Urls,
    string AuthToken);

internal static class DahliaElectronServerChannelCompat
{
    public static readonly InvokeEventDefinition<ElectronServerChannelConfigPayload, EmptyPayload> GetConfig =
        new("eventa:invoke:electron:server-channel:get-config");

    public static readonly InvokeEventDefinition<ElectronServerChannelConfigPayload, ElectronServerChannelApplyPayload> ApplyConfig =
        new("eventa:invoke:electron:server-channel:apply-config");

    public static readonly InvokeEventDefinition<ElectronServerChannelQrPayload, EmptyPayload> GetQrPayload =
        new("eventa:invoke:electron:server-channel:get-qr-payload");

    /// <summary>
    /// Answers the settings page from an in-memory service (the renderer
    /// always sends every config field on apply). Prefer
    /// <see cref="Attach(IEventContext, DahliaServerChannelService)"/> with a
    /// persisted service so the settings survive restarts.
    /// </summary>
    public static IDisposable Attach(IEventContext context)
    {
        return new DahliaServerChannelService().AttachHandlers(context);
    }

    /// <summary>
    /// Answers the settings page from the host's channel service (persisted
    /// config, listener lifecycle, real QR checks).
    /// </summary>
    public static IDisposable Attach(IEventContext context, DahliaServerChannelService service)
    {
        return service.AttachHandlers(context);
    }
}
