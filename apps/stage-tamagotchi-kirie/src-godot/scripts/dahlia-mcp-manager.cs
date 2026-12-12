using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

/// <summary>How to start one server: its name, validated config, extra env, and client version.</summary>
internal sealed record KirieMcpConnectRequest(
    string Name,
    KirieMcpServerConfig Config,
    Dictionary<string, string> ExtraEnv,
    string ClientVersion);

/// <summary>Starts one connected server. The stdio connection matches this shape; tests substitute a fake.</summary>
internal delegate Task<IMcpServerConnection> KirieMcpConnector(KirieMcpConnectRequest request, CancellationToken cancellationToken);

internal sealed record KirieMcpServerFailure(string Name, string Error);

internal sealed record KirieMcpServerSkipped(string Name, string Reason);

internal sealed record KirieMcpApplyResult(
    string Path,
    List<string> Started,
    List<KirieMcpServerFailure> Failed,
    List<KirieMcpServerSkipped> Skipped);

internal sealed record KirieMcpServerRuntimeStatus(
    string Name,
    string State,
    string Transport,
    string? Command,
    List<string> Args,
    int? Pid,
    string? Url,
    string? LastError);

internal sealed record KirieMcpRuntimeStatus(
    string Path,
    List<KirieMcpServerRuntimeStatus> Servers,
    long UpdatedAt);

internal sealed record KirieMcpTestResult(bool Ok, string? Error, List<string>? Tools, long DurationMs);

/// <summary>
/// Kirie's MCP host: owns the server sessions and their runtime status.
/// <c>ApplyAndRestart</c> replaces the sessions from disk; <c>StopAll</c>
/// closes them. Discovery returns a complete catalog or rejects with every
/// server failure, so a partial catalog never reports successful discovery
/// while a server's tools stay unknown.
///
/// Port of Electron's <c>createMcpManager</c> in
/// <c>src/main/services/airi/mcp-servers/index.ts</c>: the same session map,
/// the same sorted discovery with per-server failure aggregation, the same
/// host exposure policy, the same dispatch timeouts, the same
/// <c>mcp.json</c> read/write normalization, and the same connection-test
/// shape (stderr tail kept on failure), including the longer deadline a
/// bundled Wayland capture pays for Portal consent. Differences: only stdio
/// servers start (HTTP configs record an error status instead of
/// connecting); the bundled Terminal is not injected (no
/// <c>terminal.mjs</c> ships with Kirie, so the host picks no
/// <c>COMPUTER_USE_EXECUTOR</c> and forwards no Wayland session env — a
/// configured <c>airi-terminal</c> server carries its own);
/// and approval-required calls on Host-controlled servers answer
/// preparation-only, because the action manager and the approval UI behind
/// the private commit/discard requests have no Kirie counterpart yet.
/// </summary>
internal sealed class KirieMcpManager : IDisposable
{
    private sealed class Session
    {
        public required IMcpServerConnection Connection;
        public required KirieMcpServerConfig Config;
        public string? TerminalNonce;
        public string? ComputerUseNonce;
        public CancellationTokenSource Lifetime = new();
    }

    private readonly KirieMcpConnector _connect;
    private readonly string _userDataDir;
    private readonly Action<string>? _log;
    private readonly string _clientVersion;
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KirieMcpServerRuntimeStatus> _statuses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _exposureOverrides = new(StringComparer.Ordinal);
    private long _updatedAt;
    private bool _disposed;

    public KirieMcpManager(KirieMcpConnector connect, string userDataDir, Action<string>? log = null, string clientVersion = "0.0.0")
    {
        _connect = connect;
        _userDataDir = userDataDir;
        _log = log;
        _clientVersion = clientVersion;
        _updatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private string ConfigPath => Path.Combine(_userDataDir, "mcp.json");

    private void Log(string message) => _log?.Invoke($"MCP: {message}");

    private void SetRuntimeStatus(KirieMcpServerRuntimeStatus status)
    {
        _statuses[status.Name] = status;
        _updatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    /// <summary>Creates <c>mcp.json</c> when missing so the settings page always has a file.</summary>
    public async Task<string> EnsureConfigFileAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_userDataDir);
        if (!File.Exists(ConfigPath))
            await File.WriteAllTextAsync(ConfigPath, "{\"mcpServers\":{}}\n", cancellationToken);
        return ConfigPath;
    }

    /// <summary>Reads and validates the config file.</summary>
    public async Task<KirieMcpConfigFile> ReadConfigFileAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConfigFileAsync(cancellationToken);
        return KirieMcpConfigParser.ParseConfigText(await File.ReadAllTextAsync(ConfigPath, cancellationToken));
    }

    /// <summary>Replaces the sessions from disk, recording what started, failed, or was skipped.</summary>
    public async Task<KirieMcpApplyResult> ApplyAndRestartAsync(CancellationToken cancellationToken = default)
    {
        var path = await EnsureConfigFileAsync(cancellationToken);
        var config = KirieMcpConfigParser.ParseConfigText(await File.ReadAllTextAsync(path, cancellationToken));

        _exposureOverrides.Clear();
        foreach (var (name, mode) in config.ToolExposure)
            _exposureOverrides[name] = mode;

        await StopAllAsync();
        _statuses.Clear();

        var result = new KirieMcpApplyResult(path, [], [], []);
        foreach (var (name, server) in config.Servers)
        {
            if (!server.Enabled)
            {
                result.Skipped.Add(new KirieMcpServerSkipped(name, "disabled"));
                SetRuntimeStatus(DescribeRuntime(name, server, "stopped"));
                continue;
            }

            try
            {
                await StartServerAsync(name, server, cancellationToken);
                result.Started.Add(name);
            }
            catch (Exception error)
            {
                var message = error.Message;
                result.Failed.Add(new KirieMcpServerFailure(name, message));
                SetRuntimeStatus(DescribeRuntime(name, server, "error", lastError: message));
            }
        }

        _updatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return result;
    }

    /// <summary>
    /// Starts one validated server. Host-controlled servers (the bundled
    /// Terminal's trust flags) get a fresh nonce each start, like Electron's
    /// <c>startServer</c>; the nonce travels in the child's env and marks the
    /// session whose approval-required calls stay preparation-only here.
    /// </summary>
    public async Task StartServerAsync(string name, KirieMcpServerConfig config, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (config.IsHttp)
        {
            SetRuntimeStatus(DescribeRuntime(name, config, "error", lastError: "HTTP transport is not supported in the Kirie host."));
            throw new InvalidOperationException($"MCP server \"{name}\": HTTP transport is not supported in the Kirie host.");
        }

        var extraEnv = new Dictionary<string, string>(StringComparer.Ordinal);
        string? terminalNonce = null;
        string? computerUseNonce = null;
        if (config.Env.TryGetValue(KirieMcpProtocol.TerminalControlEnabledEnv, out var terminalFlag) && terminalFlag == "1")
        {
            terminalNonce = Nonce();
            extraEnv[KirieMcpProtocol.TerminalControlNonceEnv] = terminalNonce;
        }

        if (config.Env.TryGetValue(KirieMcpProtocol.ComputerUseControlEnabledEnv, out var computerUseFlag) && computerUseFlag == "1")
        {
            computerUseNonce = Nonce();
            extraEnv[KirieMcpProtocol.ComputerUseControlNonceEnv] = computerUseNonce;
        }

        using var timeout = new CancellationTokenSource(KirieMcpProtocol.McpRequestMaxTotalTimeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var connection = await _connect(new KirieMcpConnectRequest(name, config, extraEnv, _clientVersion), linked.Token);
        var session = new Session
        {
            Connection = connection,
            Config = config,
            TerminalNonce = terminalNonce,
            ComputerUseNonce = computerUseNonce,
        };
        _sessions[name] = session;
        SetRuntimeStatus(DescribeRuntime(name, config, "running", Pid: connection.Pid));
        Log($"server \"{name}\" started (pid {connection.Pid?.ToString() ?? "unknown"}).");
    }

    /// <summary>
    /// Returns the current catalog, or a descriptor from only the named
    /// server for an exact tool name. A failed server rejects with every
    /// failure instead of reporting a partial catalog.
    /// </summary>
    public async Task<List<ElectronMcpToolDescriptorPayload>> ListToolsAsync(string? qualifiedName = null, CancellationToken cancellationToken = default)
    {
        var target = qualifiedName is null ? ((string ServerName, string ToolName)?)null : KirieMcpProtocol.ParseQualifiedToolName(qualifiedName);
        var entries = _sessions
            .Where(entry => target is null || entry.Key == target.Value.ServerName)
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ToList();

        var tools = new List<ElectronMcpToolDescriptorPayload>();
        var failures = new List<Exception>();
        foreach (var (serverName, session) in entries)
        {
            try
            {
                using var timeout = new CancellationTokenSource(KirieMcpProtocol.McpRequestMaxTotalTimeoutMs);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                var catalog = await session.Connection.ListToolsAsync(linked.Token);
                if (_sessions.TryGetValue(serverName, out var current) && current == session)
                    SetRuntimeStatus(DescribeRuntime(serverName, session.Config, "running", Pid: session.Connection.Pid));
                foreach (var tool in catalog)
                {
                    var toolName = tool["name"]?.GetValue<string>();
                    if (toolName is null || (target is not null && toolName != target.Value.ToolName))
                        continue;
                    var description = tool["description"]?.GetValue<string>();
                    if (serverName == KirieMcpProtocol.BundledTerminalServerName && toolName == "terminal_exec")
                        description = KirieMcpProtocol.AugmentTerminalExecDescription(
                            description,
                            session.Config.Env.TryGetValue("COMPUTER_USE_EXECUTOR", out var executor) && executor == "auv-wayland");
                    tools.Add(new ElectronMcpToolDescriptorPayload(
                        serverName,
                        $"{serverName}{KirieMcpProtocol.ToolNameSeparator}{toolName}",
                        toolName,
                        description,
                        tool["inputSchema"] as JsonObject ?? new JsonObject(),
                        KirieMcpToolExposure.ExposureOf(
                            serverName, toolName,
                            _exposureOverrides.TryGetValue($"{serverName}{KirieMcpProtocol.ToolNameSeparator}{toolName}", out var configured) ? configured : null,
                            session.TerminalNonce is not null,
                            session.ComputerUseNonce is not null),
                        KirieMcpToolExposure.DefaultExposureOf(serverName, toolName)));
                }
            }
            catch (Exception error)
            {
                if (_sessions.TryGetValue(serverName, out var current) && current == session)
                    SetRuntimeStatus(DescribeRuntime(serverName, session.Config, "error", lastError: error.Message));
                Log($"failed to list tools from server \"{serverName}\": {error.Message}");
                failures.Add(new InvalidOperationException($"MCP server \"{serverName}\": {error.Message}", error));
            }
        }

        if (failures.Count > 0)
            throw new AggregateException(string.Join("\n", failures.Select(failure => failure.Message)), failures);
        return tools;
    }

    /// <summary>
    /// Dispatches the exact tool name once. A failed reply does not prove the
    /// absence of effects, so transport failures propagate instead of
    /// reporting a failed dispatch. Host-controlled approval flows answer
    /// preparation-only: the Kirie host cannot approve a dispatch yet.
    /// </summary>
    public async Task<ElectronMcpCallToolResultPayload> CallToolAsync(
        string name,
        JsonObject? arguments,
        CancellationToken cancellationToken = default)
    {
        string serverName;
        string toolName;
        try
        {
            (serverName, toolName) = KirieMcpProtocol.ParseQualifiedToolName(name);
        }
        catch (Exception error)
        {
            return Payload(KirieMcpProtocol.FailedBeforeDispatchResult(error.Message));
        }

        if (!_sessions.TryGetValue(serverName, out var session))
            return Payload(KirieMcpProtocol.FailedBeforeDispatchResult($"mcp server is not running: {serverName}"));
        var exposure = KirieMcpToolExposure.ExposureOf(
            serverName, toolName,
            _exposureOverrides.TryGetValue(name, out var configured) ? configured : null,
            session.TerminalNonce is not null,
            session.ComputerUseNonce is not null);
        if (exposure == KirieMcpToolExposure.Disabled)
            return Payload(KirieMcpProtocol.FailedBeforeDispatchResult($"MCP tool is disabled by the Host: {name}"));

        // A Wayland display capture waits out Portal consent; every other call keeps the ordinary deadline.
        var capturesWayland = KirieMcpProtocol.IsWaylandCaptureCall(serverName, toolName, arguments, session.Config.Env);
        using var timeout = new CancellationTokenSource(
            capturesWayland ? KirieMcpProtocol.WaylandMcpRequestTimeoutMs : KirieMcpProtocol.McpRequestMaxTotalTimeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lifetime.Token, timeout.Token);
        var result = KirieMcpProtocol.NormalizeCallToolResult(
            await session.Connection.CallToolAsync(toolName, arguments ?? new JsonObject(), meta: null, linked.Token));

        if (result["structuredContent"] is JsonObject structured
            && structured["status"]?.GetValue<string>() == "approval_required"
            && ((toolName == "terminal_exec" && session.TerminalNonce is not null) || session.ComputerUseNonce is not null))
        {
            // The action manager and approval UI behind the private
            // commit/discard requests have no Kirie counterpart yet: confirm
            // preparation and dispatch nothing.
            var snapshotError = toolName == "terminal_exec"
                ? KirieMcpTerminalApproval.ValidatePreparedTerminal(structured["preparedTerminal"] as JsonObject)
                : null;
            if (snapshotError is not null)
                Log($"server \"{serverName}\" prepared an invalid Terminal operation: {snapshotError}");
            return KirieMcpTerminalApproval.PreparationRequiredResult();
        }

        result["dispatchOutcome"] = "response_received";
        return Payload(result);
    }

    /// <summary>Closes every session. Never throws.</summary>
    public async Task StopAllAsync()
    {
        foreach (var (name, session) in _sessions)
        {
            try
            {
                session.Lifetime.Cancel();
            }
            catch
            {
                // A cancelled lifetime still closes below.
            }

            try
            {
                await session.Connection.CloseAsync();
            }
            catch (Exception error)
            {
                Log($"server \"{name}\" close failed: {error.Message}");
            }

            try
            {
                session.Lifetime.Dispose();
            }
            catch
            {
                // Teardown must never break the host.
            }

            SetRuntimeStatus(DescribeRuntime(name, session.Config, "stopped"));
        }

        _sessions.Clear();
    }

    public KirieMcpRuntimeStatus GetRuntimeStatus()
    {
        return new KirieMcpRuntimeStatus(
            ConfigPath,
            _statuses.Values.OrderBy(status => status.Name, StringComparer.Ordinal).ToList(),
            _updatedAt);
    }

    public async Task<(string Path, string Text)> ReadConfigTextAsync(CancellationToken cancellationToken = default)
    {
        var path = await EnsureConfigFileAsync(cancellationToken);
        return (path, await File.ReadAllTextAsync(path, cancellationToken));
    }

    /// <summary>Validates the draft and writes it back normalized, like Electron's writeConfigText.</summary>
    public async Task<(string Path, string Text)> WriteConfigTextAsync(string text, CancellationToken cancellationToken = default)
    {
        var path = await EnsureConfigFileAsync(cancellationToken);
        var normalized = KirieMcpConfigParser.NormalizeConfigText(text);
        await File.WriteAllTextAsync(path, normalized, cancellationToken);
        return (path, normalized);
    }

    /// <summary>
    /// Connects to one server definition, lists its tools, and closes it.
    /// Never starts a session. A noisy failed server keeps only the tail of
    /// its stderr so it cannot flood the settings UI.
    /// </summary>
    public async Task<KirieMcpTestResult> TestServerAsync(string name, KirieMcpServerConfig config, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        IMcpServerConnection? connection = null;
        try
        {
            using var connectTimeout = new CancellationTokenSource(KirieMcpProtocol.McpRequestMaxTotalTimeoutMs);
            using var connectLinked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connectTimeout.Token);
            try
            {
                connection = await _connect(
                    new KirieMcpConnectRequest(name, config, new Dictionary<string, string>(StringComparer.Ordinal), _clientVersion),
                    connectLinked.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"connect timed out after {KirieMcpProtocol.McpRequestMaxTotalTimeoutMs}ms");
            }

            using var listTimeout = new CancellationTokenSource(KirieMcpProtocol.McpRequestMaxTotalTimeoutMs);
            using var listLinked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, listTimeout.Token);
            List<string> tools;
            try
            {
                tools = (await connection.ListToolsAsync(listLinked.Token))
                    .Select(tool => tool["name"]?.GetValue<string>())
                    .Where(toolName => toolName is not null)
                    .Select(toolName => toolName!)
                    .ToList();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"tools/list timed out after {KirieMcpProtocol.McpRequestMaxTotalTimeoutMs}ms");
            }

            Log($"server \"{name}\" test listed {tools.Count} tools.");
            return new KirieMcpTestResult(true, null, tools, ElapsedMs(started));
        }
        catch (Exception error)
        {
            var message = error.Message;
            var stderr = connection?.ReadStderrTail(KirieMcpProtocol.McpTestStderrMaxChars).Trim() ?? string.Empty;
            return new KirieMcpTestResult(false, stderr.Length > 0 ? $"{message}\n\n{stderr}" : message, null, ElapsedMs(started));
        }
        finally
        {
            if (connection is not null)
            {
                try
                {
                    await connection.CloseAsync();
                }
                catch
                {
                    // A failed test must not leak its teardown error.
                }
            }
        }
    }

    /// <summary>Reads the bundled Terminal runner directory. Missing service or an unreadable state returns null.</summary>
    public async Task<string?> ReadBundledTerminalCwdAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await DirectCallAsync(KirieMcpProtocol.BundledTerminalServerName, "terminal_get_state", new JsonObject(), cancellationToken);
            var cwd = result["structuredContent"]?["terminalState"]?["effectiveCwd"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(cwd) ? null : cwd;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads the bundled Desktop foreground application for Computer Use Auto.</summary>
    public async Task<(string AppName, string? WindowTitle)?> ReadBundledForegroundAsync(CancellationToken cancellationToken = default)
    {
        var runState = await ReadDesktopRunStateAsync(cancellationToken);
        if (runState?["foregroundContext"] is not JsonObject context
            || context["available"]?.GetValue<bool>() != true
            || string.IsNullOrWhiteSpace(context["appName"]?.GetValue<string>()))
            return null;
        return (context["appName"]!.GetValue<string>(), context["windowTitle"]?.GetValue<string>());
    }

    /// <summary>Reads one grounding target and its snapshot identity for a desktop click target id.</summary>
    public async Task<(string Label, string SnapshotId)?> ReadGroundingCandidateAsync(string candidateId, CancellationToken cancellationToken = default)
    {
        var snapshot = (await ReadDesktopRunStateAsync(cancellationToken))?["lastGroundingSnapshot"] as JsonObject;
        var snapshotId = snapshot?["snapshotId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(snapshotId) || snapshot?["targetCandidates"] is not JsonArray candidates)
            return null;
        foreach (var candidate in candidates)
        {
            if (candidate is JsonObject entry
                && entry["id"]?.GetValue<string>() == candidateId
                && !string.IsNullOrWhiteSpace(entry["label"]?.GetValue<string>()))
                return (entry["label"]!.GetValue<string>(), snapshotId!);
        }

        return null;
    }

    private async Task<JsonObject?> ReadDesktopRunStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await DirectCallAsync(KirieMcpProtocol.BundledTerminalServerName, "desktop_get_state", new JsonObject(), cancellationToken);
            return result["structuredContent"]?["runState"] as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    private async Task<JsonObject> DirectCallAsync(string serverName, string toolName, JsonObject arguments, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(serverName, out var session))
            throw new InvalidOperationException($"mcp server is not running: {serverName}");
        using var timeout = new CancellationTokenSource(KirieMcpProtocol.McpRequestTimeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lifetime.Token, timeout.Token);
        return KirieMcpProtocol.NormalizeCallToolResult(
            await session.Connection.CallToolAsync(toolName, arguments, meta: null, linked.Token));
    }

    private static KirieMcpServerRuntimeStatus DescribeRuntime(
        string name,
        KirieMcpServerConfig config,
        string state,
        int? Pid = null,
        string? lastError = null)
    {
        if (config.IsHttp)
            return new KirieMcpServerRuntimeStatus(name, state, "http", null, [], null, config.Url, lastError);
        return new KirieMcpServerRuntimeStatus(name, state, "stdio", config.Command, new List<string>(config.Args), Pid, null, lastError);
    }

    private static ElectronMcpCallToolResultPayload Payload(JsonObject result)
    {
        return new ElectronMcpCallToolResultPayload(
            result["content"] as JsonArray,
            result["structuredContent"] as JsonObject,
            result["toolResult"],
            result["isError"]?.GetValue<bool>(),
            result["dispatchOutcome"]?.GetValue<string>());
    }

    private static string Nonce()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    }

    private static long ElapsedMs(long started)
    {
        return (long)Math.Round((double)(Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var (_, session) in _sessions)
        {
            try
            {
                session.Lifetime.Cancel();
                session.Connection.Dispose();
                session.Lifetime.Dispose();
            }
            catch
            {
                // Teardown must never break the host.
            }
        }

        _sessions.Clear();
    }
}
