using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eventa;
using Godot;

/// <summary>
/// Persisted extension host enablement and discovery metadata.
/// Port of Electron's <c>plugins/host/config.ts</c>
/// (<c>createExtensionHostConfigStore</c>): the same document shape
/// (<c>enabled</c>, <c>autoReload</c>, <c>known</c> id-to-path map) stored
/// as <c>extensions-v1.json</c> next to the app data, with the same
/// fall-back-to-default auto-heal when the file is missing or corrupt.
/// Plain file IO; no engine calls, safe under the test harness.
/// </summary>
internal sealed record KirieExtensionConfig(
    List<string> Enabled,
    List<string> AutoReload,
    Dictionary<string, KirieExtensionKnownEntry> Known);

internal sealed record KirieExtensionKnownEntry(string Path);

internal sealed class KiriePluginConfigStore
{
    public const string FileName = "extensions-v1.json";

    private readonly string _path;

    public KiriePluginConfigStore(string userDataDir)
    {
        _path = Path.Combine(userDataDir, FileName);
    }

    public static KirieExtensionConfig Default()
    {
        return new KirieExtensionConfig([], [], new Dictionary<string, KirieExtensionKnownEntry>(StringComparer.Ordinal));
    }

    public KirieExtensionConfig Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return Default();
            }

            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            var root = document.RootElement;
            var config = new KirieExtensionConfig(
                root.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.Array
                    ? enabled.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
                    : [],
                root.TryGetProperty("autoReload", out var autoReload) && autoReload.ValueKind == JsonValueKind.Array
                    ? autoReload.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
                    : [],
                []);
            if (root.TryGetProperty("known", out var known) && known.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in known.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Object
                        && property.Value.TryGetProperty("path", out var path)
                        && path.ValueKind == JsonValueKind.String)
                    {
                        config.Known[property.Name] = new KirieExtensionKnownEntry(path.GetString() ?? string.Empty);
                    }
                }
            }

            return config;
        }
        catch
        {
            return Default();
        }
    }

    public void Save(KirieExtensionConfig config)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var node = new JsonObject
        {
            ["enabled"] = new JsonArray(config.Enabled.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
            ["autoReload"] = new JsonArray(config.AutoReload.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
            ["known"] = new JsonObject(config.Known.Select(pair =>
                KeyValuePair.Create<string, JsonNode?>(pair.Key, new JsonObject { ["path"] = pair.Value.Path })).ToArray()),
        };
        File.WriteAllText(_path, node.ToJsonString() + "\n");
    }
}

/// <summary>One parsed extension manifest (subset of the v2 schema the host acts on).</summary>
internal sealed class KirieExtensionManifest
{
    public required string Id { get; init; }
    public required string Version { get; init; }
    public List<string> Runtimes { get; init; } = [];
    public Dictionary<string, string> Entrypoints { get; init; } = new(StringComparer.Ordinal);
    public List<KirieManifestPermission> Permissions { get; init; } = [];
    public List<KirieManifestKitProvide> Provides { get; init; } = [];
    public List<KirieManifestKitUse> Uses { get; init; } = [];
}

internal sealed record KirieManifestPermission(string Area, string Key, List<string> Actions, bool Required);

internal sealed record KirieManifestKitProvide(string Id, string Version, string? Exposure);

internal sealed record KirieManifestKitUse(string Id, string Version, bool Optional);

internal sealed record KirieManifestEntry(KirieExtensionManifest Manifest, string Path, string RootDir);

internal sealed class KiriePluginManifestException(string message) : InvalidOperationException(message);

/// <summary>
/// Minimal <c>extension.airi.json</c> (manifest v2) reader.
/// Ports the manifest half of Electron's <c>plugins/host/registry.ts</c>
/// plus the SDK's <c>parseExtensionManifest</c> as far as the host needs:
/// identity, runtimes, entrypoints, permission declarations, and kit
/// provide/use edges. Full JSON-schema validation stays with the JS
/// toolchain; this reader rejects the same malformed shapes (wrong
/// manifest version or kind, missing id, bad entrypoints) with the field
/// in the message.
/// </summary>
internal static class KiriePluginManifestReader
{
    public const string ManifestFileName = "extension.airi.json";
    public const string ManifestKind = "manifest.extension.airi.moeru.ai";

    public static KirieExtensionManifest Parse(string json, string manifestPath)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (Exception error)
        {
            throw new KiriePluginManifestException($"Extension manifest is not valid JSON: {manifestPath}: {error.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (!root.TryGetProperty("manifestVersion", out var version) || version.GetInt32() != 2)
            {
                throw new KiriePluginManifestException($"Extension manifest must declare manifestVersion 2: {manifestPath}");
            }

            if (!root.TryGetProperty("kind", out var kind) || kind.GetString() != ManifestKind)
            {
                throw new KiriePluginManifestException($"Extension manifest has an unsupported kind: {manifestPath}");
            }

            if (!root.TryGetProperty("id", out var id) || string.IsNullOrWhiteSpace(id.GetString()))
            {
                throw new KiriePluginManifestException($"Extension manifest is missing its id: {manifestPath}");
            }

            var manifest = new KirieExtensionManifest
            {
                Id = id.GetString()!,
                Version = root.TryGetProperty("version", out var manifestVersion) ? manifestVersion.GetString() ?? "0.0.0" : "0.0.0",
            };

            if (root.TryGetProperty("engines", out var engines) && engines.ValueKind == JsonValueKind.Object
                && engines.TryGetProperty("runtimes", out var runtimes) && runtimes.ValueKind == JsonValueKind.Array)
            {
                manifest.Runtimes.AddRange(runtimes.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!));
            }

            if (root.TryGetProperty("entrypoints", out var entrypoints) && entrypoints.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in entrypoints.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    {
                        manifest.Entrypoints[property.Name] = property.Value.GetString()!;
                    }
                }
            }

            if (root.TryGetProperty("permissions", out var permissions) && permissions.ValueKind == JsonValueKind.Object)
            {
                foreach (var area in permissions.EnumerateObject())
                {
                    if (area.Value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var permission in area.Value.EnumerateArray())
                    {
                        if (permission.ValueKind != JsonValueKind.Object
                            || !permission.TryGetProperty("key", out var key)
                            || string.IsNullOrWhiteSpace(key.GetString()))
                        {
                            throw new KiriePluginManifestException($"Extension manifest has an invalid permissions.{area.Name} entry: {manifestPath}");
                        }

                        manifest.Permissions.Add(new KirieManifestPermission(
                            area.Name,
                            key.GetString()!,
                            permission.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array
                                ? actions.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
                                : [],
                            permission.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True));
                    }
                }
            }

            if (root.TryGetProperty("kits", out var kits) && kits.ValueKind == JsonValueKind.Object)
            {
                if (kits.TryGetProperty("provides", out var provides) && provides.ValueKind == JsonValueKind.Array)
                {
                    foreach (var provide in provides.EnumerateArray())
                    {
                        manifest.Provides.Add(new KirieManifestKitProvide(
                            provide.TryGetProperty("id", out var provideId) ? provideId.GetString() ?? string.Empty : string.Empty,
                            provide.TryGetProperty("version", out var provideVersion) ? provideVersion.GetString() ?? string.Empty : string.Empty,
                            provide.TryGetProperty("exposure", out var exposure) ? exposure.GetString() : null));
                    }
                }

                if (kits.TryGetProperty("uses", out var uses) && uses.ValueKind == JsonValueKind.Array)
                {
                    foreach (var use in uses.EnumerateArray())
                    {
                        manifest.Uses.Add(new KirieManifestKitUse(
                            use.TryGetProperty("id", out var useId) ? useId.GetString() ?? string.Empty : string.Empty,
                            use.TryGetProperty("version", out var useVersion) ? useVersion.GetString() ?? string.Empty : string.Empty,
                            use.TryGetProperty("optional", out var optional) && optional.ValueKind == JsonValueKind.True));
                    }
                }
            }

            return manifest;
        }
    }

    public static KirieExtensionManifest ReadFile(string manifestPath)
    {
        return Parse(File.ReadAllText(manifestPath), manifestPath);
    }
}

/// <summary>
/// Activation rules for one extension set.
/// Ports the host side of Electron's <c>checkExtensionActivation</c>:
/// every enabled id must be installed, every manifest must target a
/// runtime this host can load (<c>kirie</c>, <c>web</c>, or the reused
/// <c>electron</c> entrypoint), and every required kit use must have a
/// provider among the installed manifests. Semver range evaluation stays
/// with the JS toolchain; presence decides here.
/// </summary>
internal static class KiriePluginActivation
{
    public static readonly IReadOnlyList<string> SupportedRuntimes = ["kirie", "web", "electron"];

    public static bool IsSupported(KirieExtensionManifest manifest)
    {
        return manifest.Runtimes.Count == 0
            || manifest.Runtimes.Any(runtime => SupportedRuntimes.Contains(runtime, StringComparer.Ordinal));
    }

    public static List<string> CheckActivation(IReadOnlyList<KirieExtensionManifest> installed, IReadOnlyList<string> enabledIds)
    {
        var diagnostics = new List<string>();
        var byId = installed.GroupBy(manifest => manifest.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var id in enabledIds)
        {
            if (!byId.TryGetValue(id, out var manifest))
            {
                diagnostics.Add($"Extension is not installed: {id}");
                continue;
            }

            if (!IsSupported(manifest))
            {
                diagnostics.Add($"Extension targets an unsupported runtime: {id} (runtimes: {string.Join(", ", manifest.Runtimes)})");
            }
        }

        var provided = new HashSet<string>(
            installed.SelectMany(manifest => manifest.Provides.Select(provide => provide.Id)),
            StringComparer.Ordinal);
        foreach (var manifest in installed.Where(manifest => enabledIds.Contains(manifest.Id, StringComparer.Ordinal)))
        {
            foreach (var use in manifest.Uses.Where(use => !use.Optional))
            {
                if (!provided.Contains(use.Id))
                {
                    diagnostics.Add($"Extension requires a missing kit: {manifest.Id} needs {use.Id}");
                }
            }
        }

        return diagnostics;
    }

    public static List<string> MissingKitIds(KirieExtensionManifest manifest, IReadOnlyList<KirieExtensionManifest> installed)
    {
        var provided = new HashSet<string>(
            installed.SelectMany(candidate => candidate.Provides.Select(provide => provide.Id)),
            StringComparer.Ordinal);
        return manifest.Uses
            .Where(use => !use.Optional && !provided.Contains(use.Id))
            .Select(use => use.Id)
            .ToList();
    }

    public static void ThrowIfBlocked(IReadOnlyList<KirieExtensionManifest> installed, IReadOnlyList<string> enabledIds)
    {
        var diagnostics = CheckActivation(installed, enabledIds);
        if (diagnostics.Count > 0)
        {
            throw new InvalidOperationException(string.Join('\n', diagnostics));
        }
    }
}

/// <summary>Separates active projections from session ownership retained for cleanup.</summary>
internal sealed record KirieManagedSessionSnapshot(
    List<string> LoadedExtensionIds,
    List<string> CleanupPendingExtensionIds,
    List<KirieExtensionManifest> OwnedManifests);

/// <summary>Identifies one cleanup owner that failed without hiding other cleanup results.</summary>
internal sealed record KirieSessionCleanupFailure(string Owner, Exception Error);

/// <summary>Reports whether all cleanup owners released one extension session.</summary>
internal sealed record KirieSessionCleanupReport(string ExtensionId, bool Complete, List<KirieSessionCleanupFailure> Failures);

/// <summary>
/// Owns extension sessions until runtime and asset cleanup both succeed.
/// Port of Electron's <c>ManagedExtensionSessions</c>: loaded state is only
/// an activation projection; a session that leaves it can remain here as
/// cleanup debt, and each cleanup owner records completion independently so
/// retries never repeat a completed side effect.
/// </summary>
internal sealed class KirieManagedExtensionSessions
{
    private sealed class Session
    {
        public required string ExtensionId { get; init; }
        public required string SessionId { get; init; }
        public required KirieExtensionManifest Manifest { get; init; }
        public bool Loaded { get; set; } = true;
        public int CleanupSequence { get; set; }
        public bool RuntimeCleanupRequired { get; set; } = true;
        public bool AssetCleanupRequired { get; set; } = true;
    }

    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Func<string, Task> _stopRuntime;
    private readonly Func<string, Task> _revokeAssets;
    private int _nextCleanupSequence;

    public KirieManagedExtensionSessions(Func<string, Task> stopRuntime, Func<string, Task> revokeAssets)
    {
        _stopRuntime = stopRuntime;
        _revokeAssets = revokeAssets;
    }

    public void RegisterLoaded(string extensionId, string sessionId, KirieExtensionManifest manifest)
    {
        if (_sessions.ContainsKey(extensionId))
        {
            throw new InvalidOperationException($"Extension \"{extensionId}\" still owns a managed session.");
        }

        _sessions[extensionId] = new Session { ExtensionId = extensionId, SessionId = sessionId, Manifest = manifest };
    }

    public bool HasOwnership(string extensionId)
    {
        return _sessions.ContainsKey(extensionId);
    }

    public bool IsLoaded(string extensionId)
    {
        return _sessions.TryGetValue(extensionId, out var session) && session.Loaded;
    }

    /// <summary>Returns true when the exact runtime session can create owned assets.</summary>
    public bool IsLoadedSession(string extensionId, string sessionId)
    {
        return _sessions.TryGetValue(extensionId, out var session)
            && session.Loaded
            && StringComparer.Ordinal.Equals(session.SessionId, sessionId);
    }

    public KirieManagedSessionSnapshot Snapshot()
    {
        return new KirieManagedSessionSnapshot(
            _sessions.Values.Where(session => session.Loaded).Select(session => session.ExtensionId).ToList(),
            _sessions.Values.Where(session => !session.Loaded).OrderBy(session => session.CleanupSequence).Select(session => session.ExtensionId).ToList(),
            _sessions.Values.Select(session => session.Manifest).ToList());
    }

    public async Task<(bool Ready, KirieSessionCleanupReport? Cleanup)> PrepareForLoadAsync(string extensionId)
    {
        if (!_sessions.TryGetValue(extensionId, out var session))
        {
            return (true, null);
        }

        if (session.Loaded)
        {
            return (false, null);
        }

        var report = await CleanupAsync(extensionId).ConfigureAwait(false);
        return (report.Complete, report);
    }

    public async Task<KirieSessionCleanupReport> CleanupAsync(string extensionId)
    {
        if (!_sessions.TryGetValue(extensionId, out var session))
        {
            return new KirieSessionCleanupReport(extensionId, true, []);
        }

        if (session.Loaded)
        {
            session.Loaded = false;
            session.CleanupSequence = _nextCleanupSequence;
            _nextCleanupSequence += 1;
        }

        var failures = new List<KirieSessionCleanupFailure>();
        if (session.RuntimeCleanupRequired)
        {
            try
            {
                await _stopRuntime(session.SessionId).ConfigureAwait(false);
                session.RuntimeCleanupRequired = false;
            }
            catch (Exception error)
            {
                failures.Add(new KirieSessionCleanupFailure("runtime", error));
            }
        }

        if (session.AssetCleanupRequired)
        {
            try
            {
                await _revokeAssets(session.SessionId).ConfigureAwait(false);
                session.AssetCleanupRequired = false;
            }
            catch (Exception error)
            {
                failures.Add(new KirieSessionCleanupFailure("assets", error));
            }
        }

        var complete = !session.RuntimeCleanupRequired && !session.AssetCleanupRequired;
        if (complete)
        {
            _sessions.Remove(extensionId);
        }

        return new KirieSessionCleanupReport(extensionId, complete, failures);
    }
}

/// <summary>
/// Manifest registry: discovery, snapshots, and entrypoint helpers.
/// Ports Electron's <c>plugins/host/registry.ts</c>. Discovery scans one
/// subdirectory per extension under <c>&lt;userData&gt;/extensions/v1</c>,
/// resolving symlinked directories and manifests like the Electron side and
/// skipping what does not resolve.
/// </summary>
internal static class KiriePluginRegistry
{
    public static List<KirieManifestEntry> Discover(string extensionsRoot)
    {
        var entries = new List<KirieManifestEntry>();
        Directory.CreateDirectory(extensionsRoot);
        foreach (var directory in Directory.GetDirectories(extensionsRoot))
        {
            var extensionDir = ResolveDirectory(directory);
            if (extensionDir is null)
            {
                continue;
            }

            var manifestPath = Path.Combine(extensionDir, KiriePluginManifestReader.ManifestFileName);
            var resolvedManifestPath = ResolveFile(manifestPath);
            if (resolvedManifestPath is null)
            {
                continue;
            }

            try
            {
                entries.Add(new KirieManifestEntry(
                    KiriePluginManifestReader.ReadFile(resolvedManifestPath),
                    resolvedManifestPath,
                    extensionDir));
            }
            catch
            {
                // An invalid manifest is skipped like the Electron side logs and skips it.
            }
        }

        return entries;
    }

    public static KiriePluginRegistrySnapshotPayload BuildSnapshot(
        string extensionsRoot,
        IReadOnlyList<KirieManifestEntry> entries,
        KirieExtensionConfig config,
        ISet<string> loaded)
    {
        return new KiriePluginRegistrySnapshotPayload(
            extensionsRoot,
            entries.Select(entry => new KiriePluginManifestSummaryPayload(
                entry.Manifest.Id,
                new Dictionary<string, string>(entry.Manifest.Entrypoints, StringComparer.Ordinal),
                entry.Path,
                config.Enabled.Contains(entry.Manifest.Id, StringComparer.Ordinal),
                config.AutoReload.Contains(entry.Manifest.Id, StringComparer.Ordinal),
                loaded.Contains(entry.Manifest.Id),
                !config.Known.ContainsKey(entry.Manifest.Id))).ToList());
    }

    /// <summary>
    /// Resolves the absolute runtime entrypoint path used by load and
    /// auto-reload flows. Prefers the <c>kirie</c> entrypoint, then the
    /// reused <c>electron</c> entrypoint, then <c>default</c>.
    /// </summary>
    public static string? ResolveRuntimeEntrypointPath(KirieManifestEntry entry)
    {
        string? entrypoint = null;
        foreach (var key in new[] { "kirie", "electron", "default" })
        {
            if (entry.Manifest.Entrypoints.TryGetValue(key, out var candidate) && !string.IsNullOrWhiteSpace(candidate))
            {
                entrypoint = candidate;
                break;
            }
        }

        if (string.IsNullOrEmpty(entrypoint))
        {
            return null;
        }

        var manifestDir = Path.GetDirectoryName(entry.Path) ?? entry.RootDir;
        return Path.IsPathFullyQualified(entrypoint) ? entrypoint : Path.GetFullPath(Path.Combine(manifestDir, entrypoint));
    }

    public static string AppendCacheBustKey(string entrypoint, string cacheBustKey)
    {
        var delimiter = entrypoint.Contains('?') ? '&' : '?';
        return $"{entrypoint}{delimiter}cacheBust={Uri.EscapeDataString(cacheBustKey)}";
    }

    private static string? ResolveDirectory(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is not null)
            {
                var target = info.LinkTarget is string linkTarget && !Path.IsPathFullyQualified(linkTarget)
                    ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, linkTarget))
                    : info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                return target is not null && Directory.Exists(target) ? target : null;
            }

            return info.Exists ? path : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                return target is not null && File.Exists(target) ? target : null;
            }

            return info.Exists ? path : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Owns the prepare, review, and atomic commit lifecycle for folder imports.
/// Port of Electron's <c>ExtensionDirectoryImporter</c>: prepare reads
/// package facts but never executes extension code; commit repeats
/// validation and publishes one immutable copy under the managed registry
/// root. Same limits (10 000 entries, 1 MiB manifest, 512 MiB total),
/// same symlink/entrypoint-containment rejections, same SHA-256 review
/// fingerprint. Plain file IO; no engine calls.
/// </summary>
internal sealed class KirieDirectoryImporter : IDisposable
{
    public const int MaxEntries = 10_000;
    public const long MaxManifestBytes = 1024 * 1024;
    public const long MaxTotalBytes = 512L * 1024 * 1024;

    private sealed record StoredPlan(KiriePluginImportPlanPayload Preview, string SourcePath, string Fingerprint);

    private readonly string _extensionsRoot;
    private readonly Func<string, bool> _isInstalled;
    private readonly Dictionary<string, StoredPlan> _plans = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _commitQueue = new(1, 1);
    private bool _disposed;

    public KirieDirectoryImporter(string extensionsRoot, Func<string, bool>? isInstalled = null)
    {
        _extensionsRoot = extensionsRoot;
        _isInstalled = isInstalled ?? (_ => false);
    }

    /// <summary>Removes staging copies left by a previous process.</summary>
    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var staging = Path.Combine(_extensionsRoot, ".imports");
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    public KiriePluginImportPlanPayload Prepare(string sourcePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var inspected = Inspect(sourcePath);
        AssertDestinationAvailable(inspected.Manifest.Id);

        var planId = Guid.NewGuid().ToString("N");
        var preview = new KiriePluginImportPlanPayload(
            planId,
            inspected.SourcePath,
            inspected.Manifest.Id,
            inspected.Manifest.Version,
            [.. inspected.Manifest.Runtimes],
            new Dictionary<string, string>(inspected.Manifest.Entrypoints, StringComparer.Ordinal),
            inspected.Manifest.Permissions.Select(permission => new KiriePluginImportPermissionPayload(
                permission.Area, permission.Key, [.. permission.Actions], permission.Required)).ToList(),
            inspected.Manifest.Provides.Select(kit => new KiriePluginImportKitPayload("provides", kit.Id, kit.Version, kit.Exposure, null))
                .Concat(inspected.Manifest.Uses.Select(kit => new KiriePluginImportKitPayload("uses", kit.Id, kit.Version, null, kit.Optional)))
                .ToList(),
            inspected.FileCount,
            inspected.TotalBytes);
        _plans[planId] = new StoredPlan(preview, inspected.SourcePath, inspected.Fingerprint);
        return preview;
    }

    public async Task<KirieManifestEntry> CommitAsync(string planId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _commitQueue.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_plans.TryGetValue(planId, out var stored))
            {
                throw new InvalidOperationException("Extension import plan is missing or was already used.");
            }

            var inspected = Inspect(stored.SourcePath);
            if (!StringComparer.Ordinal.Equals(inspected.Manifest.Id, stored.Preview.ExtensionId)
                || !StringComparer.Ordinal.Equals(inspected.Fingerprint, stored.Fingerprint))
            {
                throw new InvalidOperationException("Extension source changed after review. Select the folder again.");
            }

            AssertDestinationAvailable(inspected.Manifest.Id);
            Directory.CreateDirectory(_extensionsRoot);
            var stagingRoot = Path.Combine(_extensionsRoot, ".imports");
            Directory.CreateDirectory(stagingRoot);
            var stagingPath = Path.Combine(stagingRoot, planId);
            var destination = Path.Combine(_extensionsRoot, inspected.Manifest.Id);
            try
            {
                CopyDirectory(inspected.SourcePath, stagingPath);
                var staged = Inspect(stagingPath);
                if (!StringComparer.Ordinal.Equals(staged.Manifest.Id, inspected.Manifest.Id)
                    || !StringComparer.Ordinal.Equals(staged.Fingerprint, inspected.Fingerprint))
                {
                    throw new InvalidOperationException("Extension copy does not match the reviewed package.");
                }

                AssertDestinationAvailable(inspected.Manifest.Id);
                Directory.Move(stagingPath, destination);
                _plans.Remove(planId);
                var manifestPath = Path.Combine(destination, KiriePluginManifestReader.ManifestFileName);
                return new KirieManifestEntry(staged.Manifest, manifestPath, destination);
            }
            catch
            {
                if (Directory.Exists(stagingPath))
                {
                    Directory.Delete(stagingPath, recursive: true);
                }

                throw;
            }
        }
        finally
        {
            _commitQueue.Release();
        }
    }

    public void Cancel(string planId)
    {
        _plans.Remove(planId);
    }

    public void Dispose()
    {
        _disposed = true;
        _plans.Clear();
        _commitQueue.Dispose();
    }

    internal static bool IsContainedPath(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathFullyQualified(relative);
    }

    private void AssertDestinationAvailable(string extensionId)
    {
        if (_isInstalled(extensionId) || Directory.Exists(Path.Combine(_extensionsRoot, extensionId)))
        {
            throw new InvalidOperationException($"Extension is already installed: {extensionId}");
        }
    }

    private sealed record InspectedPackage(string SourcePath, KirieExtensionManifest Manifest, int FileCount, long TotalBytes, string Fingerprint);

    private static InspectedPackage Inspect(string sourcePath)
    {
        var attributes = File.GetAttributes(sourcePath);
        if (!attributes.HasFlag(FileAttributes.Directory) || IsLink(sourcePath))
        {
            throw new InvalidOperationException($"Extension source must be a regular directory: {sourcePath}");
        }

        var sourceRoot = Path.GetFullPath(sourcePath);
        var manifestPath = Path.Combine(sourceRoot, KiriePluginManifestReader.ManifestFileName);
        AssertRegularFile(manifestPath, "Extension manifest");

        var files = new List<(string Path, string Relative, long Size)>();
        var directories = new List<string> { "." };
        var pending = new Stack<string>();
        pending.Push(sourceRoot);
        var entryCount = 0;
        long totalBytes = 0;
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in Directory.GetFileSystemEntries(directory))
            {
                entryCount += 1;
                if (entryCount > MaxEntries)
                {
                    throw new InvalidOperationException($"Extension package exceeds the {MaxEntries} entry limit.");
                }

                var relative = Path.GetRelativePath(sourceRoot, entry);
                if (IsLink(entry))
                {
                    throw new InvalidOperationException($"Extension packages cannot contain symbolic links: {relative}");
                }

                if (Directory.Exists(entry))
                {
                    directories.Add(relative);
                    pending.Push(entry);
                    continue;
                }

                if (!File.Exists(entry))
                {
                    throw new InvalidOperationException($"Extension packages can contain only files and directories: {relative}");
                }

                var size = new FileInfo(entry).Length;
                totalBytes += size;
                if (totalBytes > MaxTotalBytes)
                {
                    throw new InvalidOperationException("Extension package exceeds the 512 MiB size limit.");
                }

                files.Add((entry, relative, size));
            }
        }

        directories.Sort(StringComparer.Ordinal);
        files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Relative, right.Relative));

        var manifestFile = files.FirstOrDefault(file =>
            StringComparer.Ordinal.Equals(file.Relative, KiriePluginManifestReader.ManifestFileName));
        if (manifestFile.Path is null)
        {
            throw new InvalidOperationException($"Extension manifest does not exist: {manifestPath}");
        }

        if (manifestFile.Size > MaxManifestBytes)
        {
            throw new InvalidOperationException("Extension manifest exceeds the 1 MiB size limit.");
        }

        var manifestBytes = ReadBounded(manifestFile.Path, manifestFile.Size, "Extension package changed during inspection. Select the folder again.");
        KirieExtensionManifest manifest;
        try
        {
            manifest = KiriePluginManifestReader.Parse(Encoding.UTF8.GetString(manifestBytes), manifestPath);
        }
        catch (KiriePluginManifestException error)
        {
            throw new InvalidOperationException($"Extension manifest is invalid: {error.Message}", error);
        }

        foreach (var entrypoint in manifest.Entrypoints.Values)
        {
            if (string.IsNullOrEmpty(entrypoint))
            {
                continue;
            }

            if (Path.IsPathFullyQualified(entrypoint))
            {
                throw new InvalidOperationException($"Imported Extension entrypoints must be relative paths: {entrypoint}");
            }

            var resolved = Path.GetFullPath(Path.Combine(sourceRoot, entrypoint));
            if (!IsContainedPath(sourceRoot, resolved) && !StringComparer.Ordinal.Equals(resolved, sourceRoot))
            {
                throw new InvalidOperationException($"Extension entrypoint escapes the package folder: {entrypoint}");
            }

            AssertRegularFile(resolved, "Extension entrypoint");
        }

        using var fingerprint = SHA256.Create();
        foreach (var directory in directories)
        {
            FingerprintUpdate(fingerprint, $"directory\0{directory}\0");
        }

        foreach (var file in files)
        {
            FingerprintUpdate(fingerprint, $"file\0{file.Relative}\0{file.Size}\0");
            if (StringComparer.Ordinal.Equals(file.Relative, KiriePluginManifestReader.ManifestFileName))
            {
                fingerprint.TransformBlock(manifestBytes, 0, manifestBytes.Length, null, 0);
            }
            else
            {
                using var stream = File.OpenRead(file.Path);
                var buffer = new byte[81920];
                long bytesRead = 0;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    bytesRead += read;
                    if (bytesRead > file.Size)
                    {
                        throw new InvalidOperationException("Extension package changed during inspection. Select the folder again.");
                    }

                    fingerprint.TransformBlock(buffer, 0, read, null, 0);
                }

                if (bytesRead != file.Size)
                {
                    throw new InvalidOperationException("Extension package changed during inspection. Select the folder again.");
                }
            }

            FingerprintUpdate(fingerprint, "\0");
        }

        fingerprint.TransformFinalBlock([], 0, 0);
        var hash = fingerprint.Hash is null ? string.Empty : Convert.ToHexString(fingerprint.Hash).ToLowerInvariant();
        return new InspectedPackage(sourceRoot, manifest, files.Count, totalBytes, hash);
    }

    private static void CopyDirectory(string sourceRoot, string destinationRoot)
    {
        Directory.CreateDirectory(destinationRoot);
        var pending = new Stack<(string Source, string Destination)>();
        pending.Push((sourceRoot, destinationRoot));
        var entryCount = 0;
        long totalBytes = 0;
        while (pending.Count > 0)
        {
            var (source, destination) = pending.Pop();
            foreach (var entry in Directory.GetFileSystemEntries(source))
            {
                entryCount += 1;
                if (entryCount > MaxEntries)
                {
                    throw new InvalidOperationException($"Extension package exceeds the {MaxEntries} entry limit.");
                }

                var relative = Path.GetRelativePath(sourceRoot, entry);
                var target = Path.Combine(destination, Path.GetFileName(entry));
                if (IsLink(entry))
                {
                    throw new InvalidOperationException($"Extension packages cannot contain symbolic links: {relative}");
                }

                if (Directory.Exists(entry))
                {
                    Directory.CreateDirectory(target);
                    pending.Push((entry, target));
                    continue;
                }

                if (!File.Exists(entry))
                {
                    throw new InvalidOperationException($"Extension packages can contain only files and directories: {relative}");
                }

                var size = new FileInfo(entry).Length;
                var isManifest = StringComparer.Ordinal.Equals(relative, KiriePluginManifestReader.ManifestFileName);
                if (isManifest && size > MaxManifestBytes)
                {
                    throw new InvalidOperationException("Extension manifest exceeds the 1 MiB size limit.");
                }

                using (var input = File.OpenRead(entry))
                using (var output = new FileStream(target, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
                {
                    var buffer = new byte[81920];
                    int read;
                    long copied = 0;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        copied += read;
                        totalBytes += read;
                        if (totalBytes > MaxTotalBytes)
                        {
                            throw new InvalidOperationException("Extension package exceeds the 512 MiB size limit.");
                        }

                        if (isManifest && copied > MaxManifestBytes)
                        {
                            throw new InvalidOperationException("Extension manifest exceeds the 1 MiB size limit.");
                        }

                        output.Write(buffer, 0, read);
                    }

                    if (copied != size)
                    {
                        throw new InvalidOperationException("Extension package changed during copy. Select the folder again.");
                    }
                }
            }
        }
    }

    private static byte[] ReadBounded(string path, long expectedSize, string changedMessage)
    {
        if (expectedSize > MaxManifestBytes + 1)
        {
            throw new InvalidOperationException("Extension manifest exceeds the 1 MiB size limit.");
        }

        using var stream = File.OpenRead(path);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
            if (output.Length > MaxManifestBytes + 1)
            {
                throw new InvalidOperationException("Extension manifest exceeds the 1 MiB size limit.");
            }
        }

        if (output.Length != expectedSize || new FileInfo(path).Length != expectedSize)
        {
            throw new InvalidOperationException(changedMessage);
        }

        return output.ToArray();
    }

    private static void AssertRegularFile(string path, string label)
    {
        if (IsLink(path) || !File.Exists(path))
        {
            throw new InvalidOperationException($"{label} must be a regular file: {path}");
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    private static void FingerprintUpdate(HashAlgorithm algorithm, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        algorithm.TransformBlock(bytes, 0, bytes.Length, null, 0);
    }
}

/// <summary>
/// Extension-owned asset sessions for renderer iframes.
/// Ports the session half of Electron's
/// <c>plugins/features/static-assets/index.ts</c>
/// (<c>createExtensionAssetService</c>): the same opaque session ids, the
/// same mounted URL shape
/// (<c>/_airi/extensions/:id/sessions/:sid/ui/:assetPath</c>), and the same
/// owner/extension/global revocation scopes. The Electron half that remains
/// host-specific is deliberately not ported: there is no loopback asset HTTP
/// server in the Kirie host yet, and no Electron cookie jar to bridge, so
/// sessions are minted against a configurable base URL and served once the
/// asset server lands. <see cref="BaseUrl"/> stays empty until then, and
/// creating a session throws like the Electron side throws when its server
/// is down.
/// </summary>
internal sealed class KirieExtensionAssetService
{
    private sealed record Session(string AssetSessionId, string ExtensionId, string OwnerSessionId, string PathPrefix, long ExpiresAt);

    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Lock _mutex = new();
    private bool _started;

    public string? BaseUrl { get; set; }

    public void Start()
    {
        lock (_mutex)
        {
            _started = true;
        }
    }

    public Task StopAsync()
    {
        lock (_mutex)
        {
            _sessions.Clear();
            _started = false;
        }

        return Task.CompletedTask;
    }

    public (string Url, string AssetSessionId, long ExpiresAt) CreateSession(
        string extensionId,
        string version,
        string ownerSessionId,
        string routeAssetPath,
        string pathPrefix,
        long ttlMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extensionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSessionId);
        _ = version;

        var normalized = KirieWidgetAssetUrls.NormalizeStaticAssetPath(routeAssetPath)
            ?? throw new ArgumentOutOfRangeException(nameof(routeAssetPath), "Extension asset session routeAssetPath must be a safe extension asset path.");
        if (!string.IsNullOrEmpty(pathPrefix)
            && KirieWidgetAssetUrls.NormalizeStaticAssetPath(pathPrefix) is null
            && !pathPrefix.EndsWith("/", StringComparison.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(pathPrefix), "Extension asset session pathPrefix must be a safe asset prefix.");
        }

        string? baseUrl;
        lock (_mutex)
        {
            if (!_started)
            {
                throw new InvalidOperationException("Extension asset service is not started.");
            }

            baseUrl = BaseUrl;
        }

        if (string.IsNullOrEmpty(baseUrl))
        {
            throw new InvalidOperationException("Extension asset server base URL is unavailable; start the asset server before creating asset sessions");
        }

        var sessionId = Guid.NewGuid().ToString("N");
        var mounted = KirieWidgetAssetUrls.BuildMountedAssetPath(extensionId, sessionId, normalized)
            ?? throw new ArgumentOutOfRangeException(nameof(routeAssetPath), "Extension asset session routeAssetPath must be a safe extension asset path.");
        var session = new Session(sessionId, extensionId, ownerSessionId, pathPrefix, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ttlMs);
        lock (_mutex)
        {
            _sessions[sessionId] = session;
        }

        return (new Uri(new Uri(baseUrl, UriKind.Absolute), mounted).ToString(), sessionId, session.ExpiresAt);
    }

    public void RevokeSession(string assetSessionId)
    {
        lock (_mutex)
        {
            _sessions.Remove(assetSessionId);
        }
    }

    public void RevokeByOwnerSessionId(string ownerSessionId)
    {
        lock (_mutex)
        {
            foreach (var id in _sessions.Where(pair => StringComparer.Ordinal.Equals(pair.Value.OwnerSessionId, ownerSessionId)).Select(pair => pair.Key).ToList())
            {
                _sessions.Remove(id);
            }
        }
    }

    public void RevokeByExtensionId(string extensionId)
    {
        lock (_mutex)
        {
            foreach (var id in _sessions.Where(pair => StringComparer.Ordinal.Equals(pair.Value.ExtensionId, extensionId)).Select(pair => pair.Key).ToList())
            {
                _sessions.Remove(id);
            }
        }
    }

    public void RevokeAll()
    {
        lock (_mutex)
        {
            _sessions.Clear();
        }
    }
}

/// <summary>
/// Kirie extension host: discovery, enablement, managed sessions, folder
/// import, tool registry, asset sessions, and debug snapshots behind the
/// plugin Eventa channels.
/// Port of Electron's <c>plugins/index.ts</c> (<c>setupExtensionHost</c>)
/// and <c>plugins/host/index.ts</c>
/// (<c>setupExtensionHostServiceInternal</c>): same registry snapshot
/// semantics, same activation order (stops in reverse, starts in order,
/// retries cleanup debt), same import review lifecycle, same tools-changed
/// broadcasts.
/// Two host-specific halves are deferred and documented: extension
/// JavaScript does not execute yet (the host has no JS runtime; sessions
/// are managed records with a <c>ready</c>/<c>pending</c> phase like the
/// Electron pending sessions), and folder import takes a reviewed path
/// programmatically because the host has no native folder picker yet (the
/// prepare channel answers <c>cancelled</c> until one lands).
/// </summary>
internal sealed class KiriePluginHostService : IDisposable
{
    private readonly string _extensionsRoot;
    private readonly KiriePluginConfigStore _config;
    private readonly KirieManagedExtensionSessions _sessions;
    private readonly KirieDirectoryImporter _importer;
    private readonly KirieExtensionAssetService _assets = new();
    private readonly KirieTamagotchiToolRegistry _tools;
    private readonly Func<KirieManifestEntry, Task<string>> _startSession;
    private readonly SemaphoreSlim _activationMutex = new(1, 1);
    private readonly Dictionary<string, string> _capabilities = new(StringComparer.Ordinal);
    private IEventContext? _context;
    private List<KirieManifestEntry> _entries = [];
    private KirieExtensionAutoReload? _autoReload;
    private bool _systemEnabled = true;
    private bool _disposed;

    public KiriePluginHostService(
        string userDataDir,
        KirieTamagotchiToolRegistry? tools = null,
        IKirieGameletWidgets? widgets = null,
        Func<KirieManifestEntry, Task<string>>? startSession = null)
    {
        _extensionsRoot = Path.Combine(userDataDir, "extensions", "v1");
        _config = new KiriePluginConfigStore(userDataDir);
        _tools = tools ?? new KirieTamagotchiToolRegistry();
        Gamelets = widgets is null ? null : new KirieGameletOrchestration(widgets);
        _startSession = startSession ?? (entry => Task.FromResult(Guid.NewGuid().ToString("N")));
        _sessions = new KirieManagedExtensionSessions(
            _ => Task.CompletedTask,
            sessionId =>
            {
                _assets.RevokeByOwnerSessionId(sessionId);
                return Task.CompletedTask;
            });
        _importer = new KirieDirectoryImporter(
            _extensionsRoot,
            extensionId => _entries.Any(entry => StringComparer.Ordinal.Equals(entry.Manifest.Id, extensionId)) || _sessions.HasOwnership(extensionId));
        _importer.Initialize();
        Refresh();
        _assets.Start();
        _autoReload = new KirieExtensionAutoReload(
            () => _config.Load().AutoReload,
            () => _entries,
            _sessions.IsLoaded,
            ResolveAutoReloadWatchPaths,
            ReloadAsync,
            GD.Print);
    }

    public KirieTamagotchiToolRegistry Tools => _tools;

    /// <summary>Gamelet orchestration over the wired widget manager, if one was provided.</summary>
    public KirieGameletOrchestration? Gamelets { get; }

    public IReadOnlyList<string> ManifestIds => _entries.Select(entry => entry.Manifest.Id).ToList();

    public IDisposable Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _context = context;
        var registrations = new List<IDisposable>
        {
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginList,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(ListSnapshot())),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginSetEnabled,
                (KiriePluginSetEnabledRequestPayload payload, CancellationToken _) =>
                    SetEnabledAsync(payload.ExtensionId, payload.Enabled, payload.Path)),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginSetAutoReload,
                (KiriePluginSetAutoReloadRequestPayload payload, CancellationToken _) =>
                    Task.FromResult(SetAutoReload(payload.ExtensionId, payload.Enabled))),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginLoadEnabled,
                (EmptyPayload _, CancellationToken _) => LoadEnabledAsync()),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginLoad,
                (KiriePluginExtensionIdRequestPayload payload, CancellationToken _) => LoadAsync(payload.ExtensionId)),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginUnload,
                (KiriePluginExtensionIdRequestPayload payload, CancellationToken _) => UnloadAsync(payload.ExtensionId)),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginInspect,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(Inspect())),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginPrepareDirectoryImport,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(new KiriePluginImportPrepareResultPayload("cancelled", null))),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginCommitDirectoryImport,
                (KiriePluginCommitImportRequestPayload payload, CancellationToken _) => CommitDirectoryImportAsync(payload.PlanId)),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginCancelDirectoryImport,
                (KiriePluginCancelImportRequestPayload payload, CancellationToken _) =>
                {
                    _importer.Cancel(payload.PlanId);
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginGetAssetBaseUrl,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(_assets.BaseUrl ?? string.Empty)),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginListAgentTools,
                (EmptyPayload _, CancellationToken _) => _tools.ListAvailableDescriptorsAsync()),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginListXsaiTools,
                (EmptyPayload _, CancellationToken _) => _tools.ListSerializedXsaiToolsAsync()),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginInvokeTool,
                async (KiriePluginInvokeToolRequestPayload payload, CancellationToken _) =>
                    await _tools.InvokeAsync(payload.OwnerExtensionId, payload.Name, payload.Input).ConfigureAwait(false)
                        ?? JsonDocument.Parse("null").RootElement.Clone()),
            context.RegisterInvokeHandler(
                KiriePluginEvents.PluginUpdateCapability,
                (KiriePluginCapabilityUpdateRequestPayload payload, CancellationToken _) =>
                    Task.FromResult(UpdateCapability(payload.Key, payload.State))),
        };
        return new DisposableGroup([.. registrations]);
    }

    public KiriePluginRegistrySnapshotPayload ListSnapshot()
    {
        Refresh();
        _autoReload?.Sync();
        var config = _config.Load();
        return KiriePluginRegistry.BuildSnapshot(
            _extensionsRoot, _entries, config,
            new HashSet<string>(_sessions.Snapshot().LoadedExtensionIds, StringComparer.Ordinal));
    }

    public async Task<KiriePluginRegistrySnapshotPayload> SetEnabledAsync(string extensionId, bool enabled, string? path = null)
    {
        await _activationMutex.WaitAsync().ConfigureAwait(false);
        try
        {
            Refresh();
            var config = _config.Load();
            var nextEnabled = new HashSet<string>(config.Enabled, StringComparer.Ordinal);
            if (enabled)
            {
                nextEnabled.Add(extensionId);
            }
            else
            {
                nextEnabled.Remove(extensionId);
            }

            KiriePluginActivation.ThrowIfBlocked(_entries.Select(entry => entry.Manifest).ToList(), [.. nextEnabled]);
            var entry = _entries.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Manifest.Id, extensionId));
            var known = new Dictionary<string, KirieExtensionKnownEntry>(config.Known, StringComparer.Ordinal)
            {
                [extensionId] = new KirieExtensionKnownEntry(entry?.Path ?? path ?? string.Empty),
            };
            _config.Save(new KirieExtensionConfig([.. nextEnabled], config.AutoReload, known));
            if (!enabled)
            {
                _assets.RevokeByExtensionId(extensionId);
            }

            _autoReload?.Sync();
            var snapshot = ListSnapshot();
            EmitToolsChanged("enabled-state-changed", extensionId);
            return snapshot;
        }
        finally
        {
            _activationMutex.Release();
        }
    }

    public KiriePluginRegistrySnapshotPayload SetAutoReload(string extensionId, bool enabled)
    {
        Refresh();
        var config = _config.Load();
        var next = new HashSet<string>(config.AutoReload, StringComparer.Ordinal);
        if (enabled)
        {
            next.Add(extensionId);
        }
        else
        {
            next.Remove(extensionId);
        }

        _config.Save(new KirieExtensionConfig(config.Enabled, [.. next], config.Known));
        _autoReload?.Sync();
        return ListSnapshot();
    }

    public async Task<KiriePluginRegistrySnapshotPayload> LoadEnabledAsync()
    {
        await _activationMutex.WaitAsync().ConfigureAwait(false);
        try
        {
            Refresh();
            var config = _config.Load();
            KiriePluginActivation.ThrowIfBlocked(_entries.Select(entry => entry.Manifest).ToList(), config.Enabled);
            var loaded = new HashSet<string>(_sessions.Snapshot().LoadedExtensionIds, StringComparer.Ordinal);
            foreach (var id in _systemEnabled ? config.Enabled.Where(id => !loaded.Contains(id)) : [])
            {
                await LoadCoreAsync(id, rejectOnFailure: false).ConfigureAwait(false);
            }

            _autoReload?.Sync();
            var snapshot = ListSnapshot();
            EmitToolsChanged("load-enabled", null);
            return snapshot;
        }
        finally
        {
            _activationMutex.Release();
        }
    }

    public async Task<KiriePluginRegistrySnapshotPayload> LoadAsync(string extensionId)
    {
        await _activationMutex.WaitAsync().ConfigureAwait(false);
        try
        {
            Refresh();
            var loaded = _sessions.Snapshot().LoadedExtensionIds;
            KiriePluginActivation.ThrowIfBlocked(_entries.Select(entry => entry.Manifest).ToList(), [.. loaded, extensionId]);
            if (!_sessions.IsLoaded(extensionId))
            {
                await LoadCoreAsync(extensionId, rejectOnFailure: true).ConfigureAwait(false);
            }

            _autoReload?.Sync();
            var loadedSnapshot = ListSnapshot();
            EmitToolsChanged("loaded", extensionId);
            return loadedSnapshot;
        }
        finally
        {
            _activationMutex.Release();
        }
    }

    public async Task<KiriePluginRegistrySnapshotPayload> UnloadAsync(string extensionId)
    {
        await _activationMutex.WaitAsync().ConfigureAwait(false);
        try
        {
            Refresh();
            if (_sessions.IsLoaded(extensionId))
            {
                await UnloadCoreAsync(extensionId, rejectOnFailure: true).ConfigureAwait(false);
            }

            _autoReload?.Sync();
            var unloadedSnapshot = ListSnapshot();
            EmitToolsChanged("unloaded", extensionId);
            return unloadedSnapshot;
        }
        finally
        {
            _activationMutex.Release();
        }
    }

    public KiriePluginHostDebugSnapshotPayload Inspect()
    {
        Refresh();
        _autoReload?.Sync();
        var config = _config.Load();
        var loaded = new HashSet<string>(_sessions.Snapshot().LoadedExtensionIds, StringComparer.Ordinal);
        var installed = _entries.Select(entry => entry.Manifest).ToList();
        return new KiriePluginHostDebugSnapshotPayload(
            KiriePluginRegistry.BuildSnapshot(_extensionsRoot, _entries, config, loaded),
            _sessions.Snapshot().OwnedManifests.Select(manifest =>
            {
                var missing = KiriePluginActivation.MissingKitIds(manifest, installed);
                return new KiriePluginHostSessionPayload(
                    manifest.Id, manifest.Id, missing.Count == 0 ? "ready" : "pending",
                    missing, "kirie", manifest.Id);
            }).ToList(),
            KirieBuiltInPluginKits.All.Select(kit => new KiriePluginHostKitPayload(kit.KitId, kit.Version, [.. kit.Runtimes])).ToList(),
            [],
            _capabilities.Select(pair => new KiriePluginHostCapabilityPayload(pair.Key, pair.Value, null)).ToList(),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Folder import without a native picker: validates and plans one
    /// reviewed path the host already trusts (a future picker or the dev
    /// console supplies it). The renderer prepare channel answers
    /// <c>cancelled</c> until the picker lands.
    /// </summary>
    public KiriePluginImportPlanPayload PrepareDirectoryImport(string sourcePath)
    {
        Refresh();
        return _importer.Prepare(sourcePath);
    }

    public async Task<KiriePluginRegistrySnapshotPayload> CommitDirectoryImportAsync(string planId)
    {
        Refresh();
        var entry = await _importer.CommitAsync(planId).ConfigureAwait(false);
        if (!_entries.Any(candidate => StringComparer.Ordinal.Equals(candidate.Manifest.Id, entry.Manifest.Id)))
        {
            _entries.Add(entry);
        }

        var config = _config.Load();
        var known = new Dictionary<string, KirieExtensionKnownEntry>(config.Known, StringComparer.Ordinal)
        {
            [entry.Manifest.Id] = new KirieExtensionKnownEntry(entry.Path),
        };
        _config.Save(new KirieExtensionConfig(
            config.Enabled.Where(id => !StringComparer.Ordinal.Equals(id, entry.Manifest.Id)).ToList(),
            config.AutoReload.Where(id => !StringComparer.Ordinal.Equals(id, entry.Manifest.Id)).ToList(),
            known));
        _autoReload?.Sync();
        return ListSnapshot();
    }

    public async Task<IReadOnlyList<string>> SetSystemEnabledAsync(bool enabled)
    {
        await _activationMutex.WaitAsync().ConfigureAwait(false);
        try
        {
            Refresh();
            var config = _config.Load();
            KiriePluginActivation.ThrowIfBlocked(_entries.Select(entry => entry.Manifest).ToList(), config.Enabled);
            _systemEnabled = enabled;
            var unloaded = new List<string>();
            var loaded = new List<string>();
            if (!enabled)
            {
                foreach (var id in _sessions.Snapshot().LoadedExtensionIds.AsEnumerable().Reverse())
                {
                    await UnloadCoreAsync(id, rejectOnFailure: false).ConfigureAwait(false);
                    unloaded.Add(id);
                }
            }
            else
            {
                var current = new HashSet<string>(_sessions.Snapshot().LoadedExtensionIds, StringComparer.Ordinal);
                foreach (var id in config.Enabled.Where(id => !current.Contains(id)))
                {
                    await LoadCoreAsync(id, rejectOnFailure: false).ConfigureAwait(false);
                    loaded.Add(id);
                }
            }

            _autoReload?.Sync();
            return enabled ? loaded : unloaded;
        }
        finally
        {
            _activationMutex.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _autoReload?.Dispose();
        _assets.RevokeAll();
        _activationMutex.Dispose();
        _importer.Dispose();
    }

    private void Refresh()
    {
        _entries = KiriePluginRegistry.Discover(_extensionsRoot);
    }

    private IReadOnlyList<string> ResolveAutoReloadWatchPaths(string extensionId)
    {
        var entry = _entries.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Manifest.Id, extensionId));
        if (entry is null)
        {
            return [];
        }

        var paths = new List<string> { entry.Path };
        var runtime = KiriePluginRegistry.ResolveRuntimeEntrypointPath(entry);
        if (!string.IsNullOrEmpty(runtime))
        {
            paths.Add(runtime);
        }

        return paths.Distinct(StringComparer.Ordinal).ToList();
    }

    private async Task ReloadAsync(string extensionId, string changedPath)
    {
        await _activationMutex.WaitAsync().ConfigureAwait(false);
        try
        {
            Refresh();
            if (!_sessions.IsLoaded(extensionId))
            {
                throw new InvalidOperationException($"Extension \"{extensionId}\" cannot restart because it is not loaded.");
            }

            KiriePluginActivation.ThrowIfBlocked(
                _entries.Select(entry => entry.Manifest).ToList(),
                _sessions.Snapshot().LoadedExtensionIds);
            await UnloadCoreAsync(extensionId, rejectOnFailure: false).ConfigureAwait(false);
            await LoadCoreAsync(extensionId, rejectOnFailure: false).ConfigureAwait(false);
            _autoReload?.Sync();
            _ = changedPath;
        }
        finally
        {
            _activationMutex.Release();
        }
    }

    private async Task LoadCoreAsync(string extensionId, bool rejectOnFailure)
    {
        var (ready, cleanup) = await _sessions.PrepareForLoadAsync(extensionId).ConfigureAwait(false);
        if (!ready)
        {
            if (rejectOnFailure && cleanup is not null && !cleanup.Complete)
            {
                throw new AggregateException($"Extension cleanup failed before load: {extensionId}",
                    cleanup.Failures.Select(failure => failure.Error));
            }

            return;
        }

        if (_sessions.IsLoaded(extensionId))
        {
            return;
        }

        var entry = _entries.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Manifest.Id, extensionId))
            ?? throw new InvalidOperationException($"Extension manifest not found: {extensionId}");
        try
        {
            var sessionId = await _startSession(entry).ConfigureAwait(false);
            _sessions.RegisterLoaded(extensionId, sessionId, entry.Manifest);
        }
        catch (Exception error) when (!rejectOnFailure)
        {
            GD.Print($"Kirie: extension failed to start: {extensionId}: {error.Message}");
        }
    }

    private async Task UnloadCoreAsync(string extensionId, bool rejectOnFailure)
    {
        _autoReload?.ClearExtension(extensionId);
        var report = await _sessions.CleanupAsync(extensionId).ConfigureAwait(false);
        if (!report.Complete && rejectOnFailure)
        {
            throw new AggregateException($"Extension unload failed: {extensionId}",
                report.Failures.Select(failure => failure.Error));
        }
    }

    private void EmitToolsChanged(string reason, string? extensionId)
    {
        try
        {
            _context?.Emit(KiriePluginEvents.PluginToolsChanged, new KiriePluginToolsChangedPayload(reason, extensionId));
        }
        catch (Exception error)
        {
            GD.Print($"Kirie: plugin tools-changed broadcast failed: {error.Message}");
        }
    }

    private string UpdateCapability(string key, string state)
    {
        switch (state)
        {
            case "announced":
            case "ready":
            case "degraded":
                _capabilities[key] = state;
                break;
            case "withdrawn":
                _capabilities.Remove(key);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), $"Unsupported capability state: {state}");
        }

        return state;
    }
}
