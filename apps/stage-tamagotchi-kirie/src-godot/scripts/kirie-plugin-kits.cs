using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Built-in kit descriptors exposed by stage-tamagotchi.
/// Port of Electron's <c>plugins/kits/widget/index.ts</c> (<c>kit.widget</c>)
/// and <c>plugins/kits/gamelet/index.ts</c> (<c>kit.gamelet</c>): the same
/// kit ids, versions, runtimes, and capability keys the renderer and the
/// extension SDK expect. The host registers these on startup; extensions
/// provide or consume them through bindings.
/// </summary>
internal sealed record KiriePluginKitCapability(string Key, List<string> Actions);

internal sealed record KiriePluginKitDescriptor(
    string KitId,
    string Version,
    List<string> Runtimes,
    List<KiriePluginKitCapability> Capabilities);

internal static class KirieBuiltInPluginKits
{
    public static readonly KiriePluginKitDescriptor Widget = new(
        "kit.widget",
        "1.0.0",
        ["electron", "web"],
        [new("kit.widget.module", ["announce", "activate", "update", "withdraw"])]);

    public static readonly KiriePluginKitDescriptor Gamelet = new(
        "kit.gamelet",
        "1.0.0",
        ["electron", "web"],
        [new("kit.gamelet.runtime", ["announce", "activate", "update", "withdraw", "publish", "subscribe"])]);

    public static IReadOnlyList<KiriePluginKitDescriptor> All => [Widget, Gamelet];
}

/// <summary>
/// One Tamagotchi extension tool registration inside the host runtime.
/// Port of Electron's <c>plugins/kits/tool/registry.ts</c>
/// (<c>ToolRegistryRecord</c>).
/// </summary>
internal sealed class KirieToolRegistryRecord
{
    public required string OwnerSessionId { get; init; }
    public required string OwnerExtensionId { get; init; }
    public string? OwnerModuleId { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public List<string> Keywords { get; init; } = [];
    public List<string> Patterns { get; init; } = [];
    public JsonElement? Parameters { get; init; }
    public Func<Task<bool>>? Availability { get; init; }
    public required Func<JsonElement?, Task<JsonElement?>> Execute { get; init; }
}

/// <summary>
/// One Tamagotchi extension toolset prompt registration.
/// Port of Electron's <c>ToolsetPromptRegistryRecord</c>.
/// </summary>
internal sealed class KirieToolsetPromptRegistryRecord
{
    public required string OwnerSessionId { get; init; }
    public required string OwnerExtensionId { get; init; }
    public string? OwnerModuleId { get; init; }
    public required string Id { get; init; }
    public required JsonElement Prompt { get; init; }
    public Func<Task<bool>>? Availability { get; init; }
}

/// <summary>
/// In-memory registry for Tamagotchi extension tools.
/// Port of Electron's <c>TamagotchiToolRegistry</c>: serializable metadata
/// views for agent/xsai consumers plus invoke routing back to the owning
/// extension. No engine calls; safe under the test harness.
/// </summary>
internal sealed class KirieTamagotchiToolRegistry
{
    private readonly Dictionary<string, KirieToolRegistryRecord> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KirieToolsetPromptRegistryRecord> _toolsetPrompts = new(StringComparer.Ordinal);

    public void Register(KirieToolRegistryRecord record)
    {
        _tools[$"{record.OwnerExtensionId}:{record.Id}"] = record;
    }

    public void RegisterToolsetPrompt(KirieToolsetPromptRegistryRecord record)
    {
        _toolsetPrompts[$"{record.OwnerExtensionId}:{record.Id}"] = record;
    }

    public bool Unregister(string ownerExtensionId, string toolId)
    {
        return _tools.Remove($"{ownerExtensionId}:{toolId}");
    }

    public bool UnregisterToolsetPrompt(string ownerExtensionId, string toolsetId)
    {
        return _toolsetPrompts.Remove($"{ownerExtensionId}:{toolsetId}");
    }

    public void UnregisterOwnerSession(string ownerSessionId)
    {
        foreach (var key in _tools.Where(pair => pair.Value.OwnerSessionId == ownerSessionId).Select(pair => pair.Key).ToList())
        {
            _tools.Remove(key);
        }

        foreach (var key in _toolsetPrompts.Where(pair => pair.Value.OwnerSessionId == ownerSessionId).Select(pair => pair.Key).ToList())
        {
            _toolsetPrompts.Remove(key);
        }
    }

    public void UnregisterOwnerScope(string ownerSessionId, string? ownerModuleId)
    {
        foreach (var key in _tools.Where(pair => pair.Value.OwnerSessionId == ownerSessionId && pair.Value.OwnerModuleId == ownerModuleId).Select(pair => pair.Key).ToList())
        {
            _tools.Remove(key);
        }

        foreach (var key in _toolsetPrompts.Where(pair => pair.Value.OwnerSessionId == ownerSessionId && pair.Value.OwnerModuleId == ownerModuleId).Select(pair => pair.Key).ToList())
        {
            _toolsetPrompts.Remove(key);
        }
    }

    public void Clear()
    {
        _tools.Clear();
        _toolsetPrompts.Clear();
    }

    public async Task<List<KiriePluginAgentToolPayload>> ListAvailableDescriptorsAsync()
    {
        var items = new List<KiriePluginAgentToolPayload>();
        foreach (var record in _tools.Values)
        {
            if (record.Availability is not null && !await record.Availability().ConfigureAwait(false))
            {
                continue;
            }

            items.Add(new KiriePluginAgentToolPayload(
                record.Id,
                record.Title,
                record.Description,
                new KiriePluginToolActivationPayload([.. record.Keywords], [.. record.Patterns])));
        }

        return items;
    }

    public async Task<List<KiriePluginToolsetPromptPayload>> ListToolsetPromptsAsync()
    {
        var prompts = new List<KiriePluginToolsetPromptPayload>();
        foreach (var record in _toolsetPrompts.Values)
        {
            if (record.Availability is not null && !await record.Availability().ConfigureAwait(false))
            {
                continue;
            }

            prompts.Add(new KiriePluginToolsetPromptPayload(record.OwnerExtensionId, record.Id, record.Prompt));
        }

        return prompts;
    }

    public async Task<KiriePluginXsaiToolsetPayload> ListSerializedXsaiToolsAsync()
    {
        var items = new List<KiriePluginXsaiToolPayload>();
        foreach (var record in _tools.Values)
        {
            if (record.Availability is not null && !await record.Availability().ConfigureAwait(false))
            {
                continue;
            }

            items.Add(new KiriePluginXsaiToolPayload(
                record.OwnerExtensionId,
                record.Id,
                record.Description,
                record.Parameters));
        }

        return new KiriePluginXsaiToolsetPayload(items, await ListToolsetPromptsAsync().ConfigureAwait(false));
    }

    public Task<JsonElement?> InvokeAsync(string ownerExtensionId, string toolId, JsonElement? input)
    {
        var key = $"{ownerExtensionId}:{toolId}";
        if (!_tools.TryGetValue(key, out var record))
        {
            throw new InvalidOperationException($"Tamagotchi extension tool not found: {key}");
        }

        return record.Execute(input);
    }
}

/// <summary>
/// One widget iframe asset as seen from the mounted <c>/ui</c> route.
/// Port of Electron's <c>plugins/kits/widget/asset-url.ts</c>
/// (<c>WidgetAssetRoute</c>).
/// </summary>
internal sealed record KirieWidgetAssetRoute(string RouteAssetPath, string SessionPathPrefix);

/// <summary>
/// Widget asset URL helpers. Ports <c>resolveWidgetAssetRoute</c>,
/// <c>normalizeStaticAssetPath</c>, and <c>buildMountedStaticAssetPath</c>
/// from Electron's widget kit and http-server static assets: the same
/// <c>/ui</c> route semantics and the same mounted route shape
/// (<c>/_airi/extensions/:id/sessions/:sid/ui/:assetPath</c>).
/// No engine calls; safe under the test harness.
/// </summary>
internal static class KirieWidgetAssetUrls
{
    private static readonly Regex SafeSegmentPattern = new(@"^[\w.+-]+$", RegexOptions.Compiled);

    public static string? NormalizeStaticAssetPath(string value)
    {
        var normalized = value.Trim().Replace('\\', '/');
        if (normalized.Length == 0)
        {
            return null;
        }

        var segments = new List<string>();
        foreach (var rawSegment in normalized.Split('/'))
        {
            string? decoded;
            try
            {
                decoded = Uri.UnescapeDataString(rawSegment).Trim();
            }
            catch
            {
                return null;
            }

            if (decoded.Length == 0)
            {
                continue;
            }

            if (decoded.Contains('/') || decoded.Contains('\\'))
            {
                return null;
            }

            segments.Add(decoded);
        }

        if (segments.Count == 0 || segments.Any(segment => segment is "." or ".."))
        {
            return null;
        }

        return string.Join('/', segments);
    }

    public static bool IsSafeRouteSegment(string segment)
    {
        return segment.Length > 0
            && !segment.Contains('/')
            && !segment.Contains('\\')
            && SafeSegmentPattern.IsMatch(segment);
    }

    /// <summary>
    /// Normalizes a widget iframe asset path into <c>/ui</c> route semantics.
    /// Port of <c>resolveWidgetAssetRoute</c>.
    /// </summary>
    public static KirieWidgetAssetRoute? Resolve(string assetPath)
    {
        var trimmed = assetPath.Trim().Replace('\\', '/');
        if (trimmed.Length == 0)
        {
            return null;
        }

        var withoutPrefix = trimmed.StartsWith("./", StringComparison.Ordinal)
            ? trimmed[2..]
            : trimmed;
        var normalized = NormalizeStaticAssetPath(withoutPrefix);
        if (normalized is null)
        {
            return null;
        }

        var routeAssetPath = normalized.StartsWith("ui/", StringComparison.Ordinal)
            ? normalized[3..]
            : normalized;
        if (routeAssetPath.Length == 0)
        {
            return null;
        }

        var segments = routeAssetPath.Split('/').Where(part => part.Length > 0).ToArray();
        if (segments.Length <= 1)
        {
            return new KirieWidgetAssetRoute(
                routeAssetPath,
                normalized.StartsWith("ui/", StringComparison.Ordinal) ? string.Empty : routeAssetPath);
        }

        return new KirieWidgetAssetRoute(routeAssetPath, string.Join('/', segments[..^1]) + "/");
    }

    /// <summary>
    /// Builds a session-scoped mounted plugin asset route path.
    /// Port of <c>buildMountedStaticAssetPath</c>.
    /// </summary>
    public static string? BuildMountedAssetPath(string extensionId, string assetSessionId, string assetPath)
    {
        if (!IsSafeRouteSegment(extensionId) || !IsSafeRouteSegment(assetSessionId))
        {
            return null;
        }

        var normalized = NormalizeStaticAssetPath(assetPath);
        if (normalized is null)
        {
            return null;
        }

        var encodedPath = string.Join('/', normalized.Split('/').Select(Uri.EscapeDataString));
        return $"/_airi/extensions/{Uri.EscapeDataString(extensionId)}/sessions/{Uri.EscapeDataString(assetSessionId)}/ui/{encodedPath}";
    }
}

/// <summary>
/// Widget manager surface consumed by the gamelet orchestration runtime.
/// Port of Electron's <c>ExtensionHostGameletWidgetsManager</c>. The
/// coordinator wires this to the widget windows (see the wiring snippet:
/// an adapter over the widget Eventa invokes), so this runtime stays
/// testable without windows.
/// </summary>
internal interface IKirieGameletWidgets
{
    bool HasWidget(string id);
    Task<string> PushWidgetAsync(string id, string componentName, JsonElement componentProps, CancellationToken cancellationToken = default);
    Task UpdateWidgetAsync(string id, JsonElement componentProps, CancellationToken cancellationToken = default);
    Task RemoveWidgetAsync(string id, CancellationToken cancellationToken = default);
    Task OpenWindowAsync(string id, CancellationToken cancellationToken = default);
    Task<JsonElement> RequestWidgetIframeAsync(string id, JsonElement payload, TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>
/// Host implementation of the <c>kit.gamelet</c> lifecycle and request calls.
/// Port of Electron's <c>plugins/kits/gamelet/orchestration.ts</c>
/// (<c>createGameletOrchestrationRuntime</c>): widget ids double as gamelet
/// binding ids, and requests fan out through widget iframe requests with a
/// 30 second default timeout.
/// </summary>
internal sealed class KirieGameletOrchestration
{
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);

    private readonly IKirieGameletWidgets _widgets;

    public KirieGameletOrchestration(IKirieGameletWidgets widgets)
    {
        _widgets = widgets;
    }

    public async Task OpenAsync(string bindingId, JsonElement? payload = null, CancellationToken cancellationToken = default)
    {
        var componentProps = CreateComponentProps(bindingId, payload);
        if (_widgets.HasWidget(bindingId))
        {
            await _widgets.UpdateWidgetAsync(bindingId, componentProps, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _widgets.PushWidgetAsync(bindingId, "extension-ui", componentProps, cancellationToken).ConfigureAwait(false);
        }

        await _widgets.OpenWindowAsync(bindingId, cancellationToken).ConfigureAwait(false);
    }

    public Task ConfigureAsync(string bindingId, JsonElement? payload = null, CancellationToken cancellationToken = default)
    {
        return _widgets.UpdateWidgetAsync(bindingId, CreateComponentProps(bindingId, payload), cancellationToken);
    }

    public Task<JsonElement> RequestAsync(string bindingId, JsonElement payload, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (!_widgets.HasWidget(bindingId))
        {
            throw new InvalidOperationException($"Gamelet `{bindingId}` is not open.");
        }

        return _widgets.RequestWidgetIframeAsync(bindingId, payload, timeout ?? DefaultRequestTimeout, cancellationToken);
    }

    public Task CloseAsync(string bindingId, CancellationToken cancellationToken = default)
    {
        return _widgets.RemoveWidgetAsync(bindingId, cancellationToken);
    }

    public bool IsOpen(string bindingId)
    {
        return _widgets.HasWidget(bindingId);
    }

    internal static JsonElement CreateComponentProps(string bindingId, JsonElement? payload)
    {
        var node = new JsonObject
        {
            ["moduleId"] = bindingId,
            ["payload"] = payload.HasValue ? JsonNode.Parse(payload.Value.GetRawText()) : new JsonObject(),
        };
        return node.Deserialize<JsonElement>();
    }
}

/// <summary>
/// Optional extension auto-reload file watching.
/// Port of Electron's <c>plugins/features/auto-reload/index.ts</c>: after
/// registry/config/load-state changes the coordinator calls
/// <see cref="Sync"/>, which watches the manifest and runtime entrypoint of
/// every loaded auto-reload extension and reloads it 180 ms after a change.
/// Callbacks (not engine calls) report reloads, so this stays usable off the
/// main thread; logging goes through the injected <c>log</c> callback.
/// </summary>
internal sealed class KirieExtensionAutoReload : IDisposable
{
    private readonly Func<IReadOnlyList<string>> _getAutoReloadIds;
    private readonly Func<IReadOnlyList<KirieManifestEntry>> _listEntries;
    private readonly Func<string, bool> _isLoaded;
    private readonly Func<string, IReadOnlyList<string>> _resolveWatchPaths;
    private readonly Func<string, string, Task> _reload;
    private readonly Action<string>? _log;
    private readonly Dictionary<string, List<FileSystemWatcher>> _watchers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Timer> _timers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Lock _mutex = new();
    private bool _disposed;

    public KirieExtensionAutoReload(
        Func<IReadOnlyList<string>> getAutoReloadIds,
        Func<IReadOnlyList<KirieManifestEntry>> listEntries,
        Func<string, bool> isLoaded,
        Func<string, IReadOnlyList<string>> resolveWatchPaths,
        Func<string, string, Task> reload,
        Action<string>? log = null)
    {
        _getAutoReloadIds = getAutoReloadIds;
        _listEntries = listEntries;
        _isLoaded = isLoaded;
        _resolveWatchPaths = resolveWatchPaths;
        _reload = reload;
        _log = log;
    }

    public void Sync()
    {
        List<string> desired;
        lock (_mutex)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var enabled = new HashSet<string>(_getAutoReloadIds(), StringComparer.Ordinal);
            var known = new HashSet<string>(_listEntries().Select(entry => entry.Manifest.Id), StringComparer.Ordinal);
            desired = enabled.Where(id => known.Contains(id) && _isLoaded(id)).ToList();
            foreach (var id in _watchers.Keys.Where(id => !desired.Contains(id)).ToList())
            {
                ClearExtensionLocked(id);
            }
        }

        foreach (var id in desired)
        {
            lock (_mutex)
            {
                if (_disposed || _watchers.ContainsKey(id))
                {
                    continue;
                }
            }

            var watchPaths = _resolveWatchPaths(id);
            if (watchPaths.Count == 0)
            {
                continue;
            }

            var watchers = new List<FileSystemWatcher>();
            foreach (var path in watchPaths)
            {
                try
                {
                    var directory = Path.GetDirectoryName(path);
                    var fileName = Path.GetFileName(path);
                    if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName) || !Directory.Exists(directory))
                    {
                        continue;
                    }

                    var watcher = new FileSystemWatcher(directory, fileName)
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                        EnableRaisingEvents = true,
                    };
                    FileSystemEventHandler onChange = (_, _) => ScheduleReload(id, path);
                    RenamedEventHandler onRenamed = (_, args) => ScheduleReload(id, args.FullPath);
                    watcher.Changed += onChange;
                    watcher.Created += onChange;
                    watcher.Renamed += onRenamed;
                    watcher.Error += (_, _) => { };
                    watchers.Add(watcher);
                }
                catch
                {
                    // One unwatched file must not stop the others.
                }
            }

            lock (_mutex)
            {
                if (_disposed)
                {
                    foreach (var watcher in watchers)
                    {
                        watcher.Dispose();
                    }

                    return;
                }

                if (watchers.Count > 0 && !_watchers.ContainsKey(id))
                {
                    _watchers[id] = watchers;
                }
                else
                {
                    foreach (var watcher in watchers)
                    {
                        watcher.Dispose();
                    }
                }
            }
        }
    }

    public void ClearExtension(string extensionId)
    {
        lock (_mutex)
        {
            ClearExtensionLocked(extensionId);
        }
    }

    public void Dispose()
    {
        lock (_mutex)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var id in _watchers.Keys.ToList())
            {
                ClearExtensionLocked(id);
            }
        }
    }

    private void ClearExtensionLocked(string extensionId)
    {
        if (_timers.Remove(extensionId, out var timer))
        {
            timer.Dispose();
        }

        if (_watchers.Remove(extensionId, out var watchers))
        {
            foreach (var watcher in watchers)
            {
                watcher.Dispose();
            }
        }
    }

    private void ScheduleReload(string extensionId, string changedPath)
    {
        lock (_mutex)
        {
            if (_disposed)
            {
                return;
            }

            if (_timers.Remove(extensionId, out var previous))
            {
                previous.Dispose();
            }

            _timers[extensionId] = new Timer(_ => _ = ReloadAsync(extensionId, changedPath), null, 180, Timeout.Infinite);
        }
    }

    private async Task ReloadAsync(string extensionId, string changedPath)
    {
        lock (_mutex)
        {
            if (_disposed || !_inFlight.Add(extensionId))
            {
                return;
            }

            if (_timers.Remove(extensionId, out var timer))
            {
                timer.Dispose();
            }
        }

        try
        {
            await _reload(extensionId, changedPath).ConfigureAwait(false);
            _log?.Invoke($"extension auto-reloaded after file change: {extensionId} {changedPath}");
        }
        catch (Exception error)
        {
            _log?.Invoke($"extension auto-reload failed: {extensionId} {changedPath}: {error.Message}");
        }
        finally
        {
            lock (_mutex)
            {
                _inFlight.Remove(extensionId);
            }
        }
    }
}
