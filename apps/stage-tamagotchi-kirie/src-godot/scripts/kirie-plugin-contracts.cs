using System.Text.Json;
using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;

internal sealed record KiriePluginManifestSummaryPayload(
    string ExtensionId,
    Dictionary<string, string> Entrypoints,
    string Path,
    bool Enabled,
    bool AutoReload,
    bool Loaded,
    bool IsNew);

internal sealed record KiriePluginRegistrySnapshotPayload(
    string Root,
    List<KiriePluginManifestSummaryPayload> Plugins);

internal sealed record KiriePluginSetEnabledRequestPayload(
    string ExtensionId,
    bool Enabled,
    string? Path);

internal sealed record KiriePluginSetAutoReloadRequestPayload(
    string ExtensionId,
    bool Enabled);

internal sealed record KiriePluginExtensionIdRequestPayload(string ExtensionId);

internal sealed record KiriePluginCommitImportRequestPayload(string PlanId);

internal sealed record KiriePluginCancelImportRequestPayload(string PlanId);

internal sealed record KiriePluginImportPermissionPayload(
    string Area,
    string Key,
    List<string> Actions,
    bool Required);

internal sealed record KiriePluginImportKitPayload(
    string Direction,
    string Id,
    string Version,
    string? Exposure,
    bool? Optional);

internal sealed record KiriePluginImportPlanPayload(
    string PlanId,
    string SourcePath,
    string ExtensionId,
    string Version,
    List<string> Runtimes,
    Dictionary<string, string> Entrypoints,
    List<KiriePluginImportPermissionPayload> Permissions,
    List<KiriePluginImportKitPayload> Kits,
    int FileCount,
    long TotalBytes);

internal sealed record KiriePluginImportPrepareResultPayload(
    string Status,
    KiriePluginImportPlanPayload? Plan);

internal sealed record KiriePluginHostSessionPayload(
    string Id,
    string ExtensionId,
    string Phase,
    List<string> MissingKitIds,
    string Runtime,
    string ModuleId);

internal sealed record KiriePluginHostKitPayload(
    string KitId,
    string Version,
    List<string> Runtimes);

internal sealed record KiriePluginHostModulePayload(
    string OwnerExtensionId,
    string OwnerSessionId,
    string ModuleId,
    string KitId,
    JsonElement? Config);

internal sealed record KiriePluginHostCapabilityPayload(
    string Key,
    string State,
    JsonElement? Metadata);

internal sealed record KiriePluginHostDebugSnapshotPayload(
    KiriePluginRegistrySnapshotPayload Registry,
    List<KiriePluginHostSessionPayload> Sessions,
    List<KiriePluginHostKitPayload> Kits,
    List<KiriePluginHostModulePayload> Modules,
    List<KiriePluginHostCapabilityPayload> Capabilities,
    long RefreshedAt);

internal sealed record KiriePluginToolActivationPayload(
    List<string> Keywords,
    List<string> Patterns);

internal sealed record KiriePluginAgentToolPayload(
    string Id,
    string Title,
    string Description,
    KiriePluginToolActivationPayload Activation);

internal sealed record KiriePluginXsaiToolPayload(
    string OwnerExtensionId,
    string Name,
    string Description,
    JsonElement? Parameters);

internal sealed record KiriePluginToolsetPromptPayload(
    string OwnerExtensionId,
    string Id,
    JsonElement Prompt);

internal sealed record KiriePluginXsaiToolsetPayload(
    List<KiriePluginXsaiToolPayload> Tools,
    List<KiriePluginToolsetPromptPayload> Prompts);

internal sealed record KiriePluginInvokeToolRequestPayload(
    string OwnerExtensionId,
    string Name,
    JsonElement? Input);

internal sealed record KiriePluginToolsChangedPayload(
    string Reason,
    string? ExtensionId);

internal sealed record KiriePluginCapabilityUpdateRequestPayload(
    string Key,
    string State,
    JsonElement? Metadata);

internal sealed record HomeAssistantPublicConfigPayload(
    string BaseUrl,
    bool HasToken,
    string TokenPreview);

internal sealed record HomeAssistantConfigUpdatePayload(
    string BaseUrl,
    string? Token);

internal sealed record HomeAssistantRequestPayload(
    string Path,
    string Method,
    JsonElement? Body,
    string? ExpectBaseUrl);

internal sealed record KirieIoTraceHubStatePayload(
    bool Collecting,
    int BufferedRecords,
    long BufferedBytes,
    long MaxBytes,
    long MaxAgeMs,
    int Late,
    int Dropped);

internal sealed record KirieIoTraceEmitRequestPayload(List<JsonElement> Records);

internal sealed record KirieIoTraceSetCollectingRequestPayload(bool Collecting);

internal sealed record KirieIoTraceSubscribeRequestPayload(JsonElement Tracks);

internal sealed record KirieIoTraceSubscribeResultPayload(
    List<JsonElement> Messages,
    string TraceClock);

internal sealed record KirieIoTraceSetTracksRequestPayload(JsonElement Tracks);

internal sealed record KirieIoTraceWantedPayload(JsonElement Tracks);

internal sealed record KirieIoTraceRecordingStatePayload(
    string Directory,
    bool Enabled,
    string? Error,
    string? FilePath);

internal sealed record KirieIoTraceRecordingSetEnabledRequestPayload(bool Enabled);

/// <summary>
/// Plugin, Home Assistant, and IO-trace channels between the Kirie renderer
/// and the Godot host. Every id keeps the Electron name from the shared
/// eventa layer (<c>shared/eventa/plugin/*</c>,
/// <c>shared/eventa/home-assistant.ts</c>, <c>shared/eventa/index.ts</c> for
/// the io-trace hub and recording contracts), so the bundled renderer needs
/// no Kirie fork to talk to this host.
/// </summary>
internal static class KiriePluginEvents
{
    public static readonly InvokeEventDefinition<KiriePluginRegistrySnapshotPayload, EmptyPayload> PluginList =
        new("eventa:invoke:electron:plugins:list");

    public static readonly InvokeEventDefinition<KiriePluginRegistrySnapshotPayload, KiriePluginSetEnabledRequestPayload> PluginSetEnabled =
        new("eventa:invoke:electron:plugins:set-enabled");

    public static readonly InvokeEventDefinition<KiriePluginRegistrySnapshotPayload, KiriePluginSetAutoReloadRequestPayload> PluginSetAutoReload =
        new("eventa:invoke:electron:plugins:set-auto-reload");

    public static readonly InvokeEventDefinition<KiriePluginRegistrySnapshotPayload, EmptyPayload> PluginLoadEnabled =
        new("eventa:invoke:electron:plugins:load-enabled");

    public static readonly InvokeEventDefinition<KiriePluginRegistrySnapshotPayload, KiriePluginExtensionIdRequestPayload> PluginLoad =
        new("eventa:invoke:electron:plugins:load");

    public static readonly InvokeEventDefinition<KiriePluginRegistrySnapshotPayload, KiriePluginExtensionIdRequestPayload> PluginUnload =
        new("eventa:invoke:electron:plugins:unload");

    public static readonly InvokeEventDefinition<KiriePluginHostDebugSnapshotPayload, EmptyPayload> PluginInspect =
        new("eventa:invoke:electron:plugins:inspect");

    public static readonly InvokeEventDefinition<KiriePluginImportPrepareResultPayload, EmptyPayload> PluginPrepareDirectoryImport =
        new("eventa:invoke:electron:plugins:import-directory:prepare");

    public static readonly InvokeEventDefinition<KiriePluginRegistrySnapshotPayload, KiriePluginCommitImportRequestPayload> PluginCommitDirectoryImport =
        new("eventa:invoke:electron:plugins:import-directory:commit");

    public static readonly InvokeEventDefinition<EmptyPayload, KiriePluginCancelImportRequestPayload> PluginCancelDirectoryImport =
        new("eventa:invoke:electron:plugins:import-directory:cancel");

    public static readonly InvokeEventDefinition<string, EmptyPayload> PluginGetAssetBaseUrl =
        new("eventa:invoke:electron:plugins:asset-base-url");

    public static readonly InvokeEventDefinition<List<KiriePluginAgentToolPayload>, EmptyPayload> PluginListAgentTools =
        new("eventa:invoke:electron:plugins:tools:list");

    public static readonly InvokeEventDefinition<KiriePluginXsaiToolsetPayload, EmptyPayload> PluginListXsaiTools =
        new("eventa:invoke:electron:plugins:tools:list-xsai");

    public static readonly InvokeEventDefinition<JsonElement, KiriePluginInvokeToolRequestPayload> PluginInvokeTool =
        new("eventa:invoke:electron:plugins:tools:invoke");

    public static readonly EventDefinition<KiriePluginToolsChangedPayload> PluginToolsChanged =
        new("eventa:event:electron:plugins:tools:changed");

    public static readonly InvokeEventDefinition<string, KiriePluginCapabilityUpdateRequestPayload> PluginUpdateCapability =
        new("eventa:invoke:electron:plugins:capability:update");

    public static readonly InvokeEventDefinition<HomeAssistantPublicConfigPayload, EmptyPayload> HomeAssistantGetConfig =
        new("eventa:invoke:home-assistant:get-config");

    public static readonly InvokeEventDefinition<HomeAssistantPublicConfigPayload, HomeAssistantConfigUpdatePayload> HomeAssistantSetConfig =
        new("eventa:invoke:home-assistant:set-config");

    public static readonly InvokeEventDefinition<JsonElement, HomeAssistantRequestPayload> HomeAssistantRequest =
        new("eventa:invoke:home-assistant:request");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieIoTraceEmitRequestPayload> IoTraceHubEmit =
        new("eventa:invoke:electron:io-trace-hub:emit");

    public static readonly InvokeEventDefinition<double, EmptyPayload> IoTraceHubPing =
        new("eventa:invoke:electron:io-trace-hub:ping");

    public static readonly InvokeEventDefinition<KirieIoTraceHubStatePayload, EmptyPayload> IoTraceHubGet =
        new("eventa:invoke:electron:io-trace-hub:get");

    public static readonly InvokeEventDefinition<KirieIoTraceHubStatePayload, KirieIoTraceSetCollectingRequestPayload> IoTraceHubSetCollecting =
        new("eventa:invoke:electron:io-trace-hub:set-collecting");

    public static readonly InvokeEventDefinition<KirieIoTraceSubscribeResultPayload, KirieIoTraceSubscribeRequestPayload> IoTraceHubSubscribe =
        new("eventa:invoke:electron:io-trace-hub:subscribe");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieIoTraceSetTracksRequestPayload> IoTraceHubSetTracks =
        new("eventa:invoke:electron:io-trace-hub:set-tracks");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> IoTraceHubUnsubscribe =
        new("eventa:invoke:electron:io-trace-hub:unsubscribe");

    public static readonly EventDefinition<List<JsonElement>> IoTraceHubFeed =
        new("eventa:event:electron:io-trace-hub:feed");

    public static readonly EventDefinition<KirieIoTraceWantedPayload> IoTraceHubWanted =
        new("eventa:event:electron:io-trace-hub:wanted");

    public static readonly EventDefinition<EmptyPayload> IoTraceHubResync =
        new("eventa:event:electron:io-trace-hub:resync");

    public static readonly InvokeEventDefinition<KirieIoTraceRecordingStatePayload, EmptyPayload> IoTraceRecordingGet =
        new("eventa:invoke:electron:io-trace-recording:get");

    public static readonly InvokeEventDefinition<KirieIoTraceRecordingStatePayload, KirieIoTraceRecordingSetEnabledRequestPayload> IoTraceRecordingSetEnabled =
        new("eventa:invoke:electron:io-trace-recording:set-enabled");

    public static readonly EventDefinition<KirieIoTraceRecordingStatePayload> IoTraceRecordingChanged =
        new("eventa:event:electron:io-trace-recording:changed");

    /// <summary>
    /// The Eventa ids, mirroring the shared eventa layer. The C# and
    /// TypeScript tests assert these stay in sync.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EventIds = new Dictionary<string, string>
    {
        ["plugins:list"] = "eventa:invoke:electron:plugins:list",
        ["plugins:set-enabled"] = "eventa:invoke:electron:plugins:set-enabled",
        ["plugins:set-auto-reload"] = "eventa:invoke:electron:plugins:set-auto-reload",
        ["plugins:load-enabled"] = "eventa:invoke:electron:plugins:load-enabled",
        ["plugins:load"] = "eventa:invoke:electron:plugins:load",
        ["plugins:unload"] = "eventa:invoke:electron:plugins:unload",
        ["plugins:inspect"] = "eventa:invoke:electron:plugins:inspect",
        ["plugins:import-directory:prepare"] = "eventa:invoke:electron:plugins:import-directory:prepare",
        ["plugins:import-directory:commit"] = "eventa:invoke:electron:plugins:import-directory:commit",
        ["plugins:import-directory:cancel"] = "eventa:invoke:electron:plugins:import-directory:cancel",
        ["plugins:asset-base-url"] = "eventa:invoke:electron:plugins:asset-base-url",
        ["plugins:tools:list"] = "eventa:invoke:electron:plugins:tools:list",
        ["plugins:tools:list-xsai"] = "eventa:invoke:electron:plugins:tools:list-xsai",
        ["plugins:tools:invoke"] = "eventa:invoke:electron:plugins:tools:invoke",
        ["plugins:tools:changed"] = "eventa:event:electron:plugins:tools:changed",
        ["plugins:capability:update"] = "eventa:invoke:electron:plugins:capability:update",
        ["home-assistant:get-config"] = "eventa:invoke:home-assistant:get-config",
        ["home-assistant:set-config"] = "eventa:invoke:home-assistant:set-config",
        ["home-assistant:request"] = "eventa:invoke:home-assistant:request",
        ["io-trace-hub:emit"] = "eventa:invoke:electron:io-trace-hub:emit",
        ["io-trace-hub:ping"] = "eventa:invoke:electron:io-trace-hub:ping",
        ["io-trace-hub:get"] = "eventa:invoke:electron:io-trace-hub:get",
        ["io-trace-hub:set-collecting"] = "eventa:invoke:electron:io-trace-hub:set-collecting",
        ["io-trace-hub:subscribe"] = "eventa:invoke:electron:io-trace-hub:subscribe",
        ["io-trace-hub:set-tracks"] = "eventa:invoke:electron:io-trace-hub:set-tracks",
        ["io-trace-hub:unsubscribe"] = "eventa:invoke:electron:io-trace-hub:unsubscribe",
        ["io-trace-hub:feed"] = "eventa:event:electron:io-trace-hub:feed",
        ["io-trace-hub:wanted"] = "eventa:event:electron:io-trace-hub:wanted",
        ["io-trace-hub:resync"] = "eventa:event:electron:io-trace-hub:resync",
        ["io-trace-recording:get"] = "eventa:invoke:electron:io-trace-recording:get",
        ["io-trace-recording:set-enabled"] = "eventa:invoke:electron:io-trace-recording:set-enabled",
        ["io-trace-recording:changed"] = "eventa:event:electron:io-trace-recording:changed",
    };
}

internal static class KiriePluginContracts
{
    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        var json = KiriePluginJsonContext.Default;
        var empty = AiriDesktopJsonContext.Default.EmptyPayload;
        return registry
            .RegisterInvoke(KiriePluginEvents.PluginList, json.KiriePluginRegistrySnapshotPayload, empty)
            .RegisterInvoke(KiriePluginEvents.PluginSetEnabled, json.KiriePluginRegistrySnapshotPayload, json.KiriePluginSetEnabledRequestPayload)
            .RegisterInvoke(KiriePluginEvents.PluginSetAutoReload, json.KiriePluginRegistrySnapshotPayload, json.KiriePluginSetAutoReloadRequestPayload)
            .RegisterInvoke(KiriePluginEvents.PluginLoadEnabled, json.KiriePluginRegistrySnapshotPayload, empty)
            .RegisterInvoke(KiriePluginEvents.PluginLoad, json.KiriePluginRegistrySnapshotPayload, json.KiriePluginExtensionIdRequestPayload)
            .RegisterInvoke(KiriePluginEvents.PluginUnload, json.KiriePluginRegistrySnapshotPayload, json.KiriePluginExtensionIdRequestPayload)
            .RegisterInvoke(KiriePluginEvents.PluginInspect, json.KiriePluginHostDebugSnapshotPayload, empty)
            .RegisterInvoke(KiriePluginEvents.PluginPrepareDirectoryImport, json.KiriePluginImportPrepareResultPayload, empty)
            .RegisterInvoke(KiriePluginEvents.PluginCommitDirectoryImport, json.KiriePluginRegistrySnapshotPayload, json.KiriePluginCommitImportRequestPayload)
            .RegisterInvoke(KiriePluginEvents.PluginCancelDirectoryImport, empty, json.KiriePluginCancelImportRequestPayload)
            .RegisterInvoke(KiriePluginEvents.PluginGetAssetBaseUrl, json.String, empty)
            .RegisterInvoke(KiriePluginEvents.PluginListAgentTools, json.ListKiriePluginAgentToolPayload, empty)
            .RegisterInvoke(KiriePluginEvents.PluginListXsaiTools, json.KiriePluginXsaiToolsetPayload, empty)
            .RegisterInvoke(KiriePluginEvents.PluginInvokeTool, json.JsonElement, json.KiriePluginInvokeToolRequestPayload)
            .RegisterEvent(KiriePluginEvents.PluginToolsChanged, json.KiriePluginToolsChangedPayload)
            .RegisterInvoke(KiriePluginEvents.PluginUpdateCapability, json.String, json.KiriePluginCapabilityUpdateRequestPayload)
            .RegisterInvoke(KiriePluginEvents.HomeAssistantGetConfig, json.HomeAssistantPublicConfigPayload, empty)
            .RegisterInvoke(KiriePluginEvents.HomeAssistantSetConfig, json.HomeAssistantPublicConfigPayload, json.HomeAssistantConfigUpdatePayload)
            .RegisterInvoke(KiriePluginEvents.HomeAssistantRequest, json.JsonElement, json.HomeAssistantRequestPayload)
            .RegisterInvoke(KiriePluginEvents.IoTraceHubEmit, empty, json.KirieIoTraceEmitRequestPayload)
            .RegisterInvoke(KiriePluginEvents.IoTraceHubPing, json.Double, empty)
            .RegisterInvoke(KiriePluginEvents.IoTraceHubGet, json.KirieIoTraceHubStatePayload, empty)
            .RegisterInvoke(KiriePluginEvents.IoTraceHubSetCollecting, json.KirieIoTraceHubStatePayload, json.KirieIoTraceSetCollectingRequestPayload)
            .RegisterInvoke(KiriePluginEvents.IoTraceHubSubscribe, json.KirieIoTraceSubscribeResultPayload, json.KirieIoTraceSubscribeRequestPayload)
            .RegisterInvoke(KiriePluginEvents.IoTraceHubSetTracks, empty, json.KirieIoTraceSetTracksRequestPayload)
            .RegisterInvoke(KiriePluginEvents.IoTraceHubUnsubscribe, empty, empty)
            .RegisterEvent(KiriePluginEvents.IoTraceHubFeed, json.ListJsonElement)
            .RegisterEvent(KiriePluginEvents.IoTraceHubWanted, json.KirieIoTraceWantedPayload)
            .RegisterEvent(KiriePluginEvents.IoTraceHubResync, empty)
            .RegisterInvoke(KiriePluginEvents.IoTraceRecordingGet, json.KirieIoTraceRecordingStatePayload, empty)
            .RegisterInvoke(KiriePluginEvents.IoTraceRecordingSetEnabled, json.KirieIoTraceRecordingStatePayload, json.KirieIoTraceRecordingSetEnabledRequestPayload)
            .RegisterEvent(KiriePluginEvents.IoTraceRecordingChanged, json.KirieIoTraceRecordingStatePayload);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(List<JsonElement>))]
[JsonSerializable(typeof(KiriePluginManifestSummaryPayload))]
[JsonSerializable(typeof(KiriePluginRegistrySnapshotPayload))]
[JsonSerializable(typeof(KiriePluginSetEnabledRequestPayload))]
[JsonSerializable(typeof(KiriePluginSetAutoReloadRequestPayload))]
[JsonSerializable(typeof(KiriePluginExtensionIdRequestPayload))]
[JsonSerializable(typeof(KiriePluginCommitImportRequestPayload))]
[JsonSerializable(typeof(KiriePluginCancelImportRequestPayload))]
[JsonSerializable(typeof(KiriePluginImportPermissionPayload))]
[JsonSerializable(typeof(KiriePluginImportKitPayload))]
[JsonSerializable(typeof(KiriePluginImportPlanPayload))]
[JsonSerializable(typeof(KiriePluginImportPrepareResultPayload))]
[JsonSerializable(typeof(KiriePluginHostSessionPayload))]
[JsonSerializable(typeof(KiriePluginHostKitPayload))]
[JsonSerializable(typeof(KiriePluginHostModulePayload))]
[JsonSerializable(typeof(KiriePluginHostCapabilityPayload))]
[JsonSerializable(typeof(KiriePluginHostDebugSnapshotPayload))]
[JsonSerializable(typeof(KiriePluginToolActivationPayload))]
[JsonSerializable(typeof(KiriePluginAgentToolPayload))]
[JsonSerializable(typeof(List<KiriePluginAgentToolPayload>))]
[JsonSerializable(typeof(KiriePluginXsaiToolPayload))]
[JsonSerializable(typeof(KiriePluginToolsetPromptPayload))]
[JsonSerializable(typeof(KiriePluginXsaiToolsetPayload))]
[JsonSerializable(typeof(KiriePluginInvokeToolRequestPayload))]
[JsonSerializable(typeof(KiriePluginToolsChangedPayload))]
[JsonSerializable(typeof(KiriePluginCapabilityUpdateRequestPayload))]
[JsonSerializable(typeof(HomeAssistantPublicConfigPayload))]
[JsonSerializable(typeof(HomeAssistantConfigUpdatePayload))]
[JsonSerializable(typeof(HomeAssistantRequestPayload))]
[JsonSerializable(typeof(KirieIoTraceHubStatePayload))]
[JsonSerializable(typeof(KirieIoTraceEmitRequestPayload))]
[JsonSerializable(typeof(KirieIoTraceSetCollectingRequestPayload))]
[JsonSerializable(typeof(KirieIoTraceSubscribeRequestPayload))]
[JsonSerializable(typeof(KirieIoTraceSubscribeResultPayload))]
[JsonSerializable(typeof(KirieIoTraceSetTracksRequestPayload))]
[JsonSerializable(typeof(KirieIoTraceWantedPayload))]
[JsonSerializable(typeof(KirieIoTraceRecordingStatePayload))]
[JsonSerializable(typeof(KirieIoTraceRecordingSetEnabledRequestPayload))]
internal sealed partial class KiriePluginJsonContext : JsonSerializerContext;
