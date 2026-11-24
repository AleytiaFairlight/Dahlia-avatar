using System.Text.Json.Nodes;
using Eventa;

/// <summary>
/// The Kirie host's channel server: the Electron
/// <c>setupServerChannel</c>/<c>createServerChannelService</c> pair
/// (<c>src/main/services/airi/channel-server/index.ts</c>) as a lifecycle
/// controller. Config normalize/apply/rollback, the start/stop/restart mutex,
/// QR payload building, and certificate-file reuse are real; the socket
/// accept loop is not (see below).
///
/// Deferred, like the MCP manager and the files-MCP sidecar: the actual
/// WebSocket listener (h3 + cross-ws + the AIRI module-bus routes and token
/// auth from <c>@proj-airi/server-runtime</c>), minting a fresh mkcert CA +
/// cert (needs the <c>mkcert</c> tooling), installing that CA into the OS
/// trust store (needs admin: <c>security add-trusted-cert</c> /
/// <c>certutil</c> / <c>update-ca-certificates</c>), and the Electron
/// <c>setCertificateVerifyProc</c> trust override (Kirie exposes no WebView
/// certificate hook). Until those land, <c>StartAsync</c> marks the listener
/// running and resolves the stored TLS files when they still cover the
/// current domains; QR pairing fails closed with the same messages Electron
/// uses when there is nothing to pair with.
/// </summary>
internal sealed class DahliaServerChannelService : IDisposable
{
    private readonly DahliaServerChannelStore _store;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly Func<IReadOnlyList<string>> _localIPs;
    private readonly Func<string> _generateToken;
    private readonly Action<string>? _logger;
    private string? _userDataDir;
    private readonly object _guard = new();
    private DahliaServerChannelConfig _config;
    private (string Cert, string Key)? _tls;
    private bool _running;
    private bool _disposed;

    public DahliaServerChannelService(
        DahliaServerChannelStore? store = null,
        Func<IReadOnlyList<string>>? localIPs = null,
        Func<string>? generateToken = null,
        Action<string>? logger = null,
        string? userDataDir = null)
    {
        _store = store ?? new DahliaServerChannelStore();
        _localIPs = localIPs ?? DahliaServerChannelConfigStore.GetLocalIPs;
        _generateToken = generateToken ?? (static () => Guid.NewGuid().ToString("D"));
        _logger = logger;
        _userDataDir = userDataDir;
        _config = _store.Current;
        _tls = TryResolveTls(_config);
    }

    public int Port { get; } = DahliaServerChannelConfigStore.GetServerChannelPort();

    public bool IsRunning
    {
        get
        {
            lock (_guard)
            {
                return _running;
            }
        }
    }

    public DahliaServerChannelConfig Config
    {
        get
        {
            lock (_guard)
            {
                return _config;
            }
        }
    }

    /// <summary>Port of <c>server.getConnectionHost()</c>.</summary>
    public IReadOnlyList<string> GetConnectionHosts()
    {
        lock (_guard)
        {
            return DahliaServerChannelConfigStore.GetConnectionHosts(_config.Hostname, _localIPs);
        }
    }

    /// <summary>
    /// Port of the <c>start</c> half of <c>setupServerChannel</c>: one
    /// listener at a time (the async-mutex), logging like the Electron
    /// original. Without the socket runtime (deferred, see the class docs)
    /// this resolves the stored TLS files and marks the listener running.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            DahliaServerChannelConfig config;
            lock (_guard)
            {
                if (_running)
                {
                    return;
                }

                config = _config;
            }

            _tls = TryResolveTls(config);
            lock (_guard)
            {
                _running = true;
            }

            Log("WebSocket server started");
        }
        catch (Exception error)
        {
            Log($"Error starting WebSocket server: {error.Message}");
            throw;
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>Port of the <c>stop</c> half: closes the listener.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_guard)
            {
                if (!_running)
                {
                    return;
                }

                _running = false;
            }

            Log("WebSocket server closed");
        }
        catch (Exception error)
        {
            Log($"Error closing WebSocket server: {error.Message}");
            throw;
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>Port of <c>server.restart()</c>.</summary>
    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_guard)
            {
                _running = false;
            }

            Log("WebSocket server closed");
            DahliaServerChannelConfig config;
            lock (_guard)
            {
                config = _config;
            }

            _tls = TryResolveTls(config);
            lock (_guard)
            {
                _running = true;
            }

            Log("WebSocket server started");
        }
        catch (Exception error)
        {
            Log($"Error restarting WebSocket server: {error.Message}");
            throw;
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>Port of <c>server.updateConfig()</c>: swaps the runtime config.</summary>
    public async Task UpdateConfigAsync(DahliaServerChannelConfig config, CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_guard)
            {
                _config = config;
            }
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>Port of the get-config invoke.</summary>
    public Task<ElectronServerChannelConfigPayload> GetConfigAsync()
    {
        DahliaServerChannelConfig config;
        lock (_guard)
        {
            config = _config;
        }

        return Task.FromResult(ToPayload(config));
    }

    /// <summary>
    /// Port of the apply-config invoke: normalizes the request, restarts the
    /// listener when TLS/host/token changed (else starts it), persists, and
    /// rolls back to the previous runtime config when the restart fails.
    /// </summary>
    public async Task<ElectronServerChannelConfigPayload> ApplyConfigAsync(
        ElectronServerChannelApplyPayload request,
        CancellationToken cancellationToken = default)
    {
        DahliaServerChannelConfig current;
        lock (_guard)
        {
            current = _config;
        }

        var next = DahliaServerChannelConfigStore.NormalizeApply(
            request.Hostname,
            request.AuthToken,
            request.TlsConfig,
            hasTlsConfig: true,
            current,
            _generateToken);
        var runtimeChanged = CanonicalTlsOrNull(next.TlsConfig) != CanonicalTlsOrNull(current.TlsConfig)
            || next.Hostname != current.Hostname
            || next.AuthToken != current.AuthToken;

        try
        {
            if (runtimeChanged)
            {
                await UpdateConfigAsync(next, cancellationToken);
                await RestartAsync(cancellationToken);
            }
            else
            {
                await StartAsync(cancellationToken);
            }

            _store.Save(next);
            return ToPayload(next);
        }
        catch (Exception error)
        {
            Log($"Failed to apply server channel configuration: {error.Message}");
            if (runtimeChanged)
            {
                try
                {
                    await UpdateConfigAsync(current, cancellationToken);
                    await RestartAsync(cancellationToken);
                }
                catch (Exception rollbackError)
                {
                    Log($"Failed to restore previous server channel configuration: {rollbackError.Message}");
                }
            }

            throw new InvalidOperationException("Failed to apply server channel configuration", error);
        }
    }

    /// <summary>
    /// Port of the get-qr-payload invoke: the real host/URL/TLS checks from
    /// <c>getServerChannelQrPayload</c>, so the card shows the same designed
    /// states (loopback bind, TLS off) instead of one blanket failure.
    /// </summary>
    public Task<ElectronServerChannelQrPayload> GetQrPayloadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DahliaServerChannelConfig config;
        IReadOnlyList<string> hosts;
        lock (_guard)
        {
            config = _config;
            hosts = DahliaServerChannelConfigStore.GetConnectionHosts(config.Hostname, _localIPs);
        }

        return Task.FromResult(DahliaServerChannelConfigStore.GetQrPayload(config, hosts, Port));
    }

    /// <summary>
    /// Answers the renderer's <c>electron:server-channel:*</c> invokes from
    /// this service. The parameterless compat <c>Attach</c> builds an
    /// in-memory service over this; Main wires a persisted one (see the
    /// coordinator snippet) so the settings page survives restarts.
    /// </summary>
    public IDisposable AttachHandlers(IEventContext context)
    {
        var get = context.RegisterInvokeHandler(
            DahliaElectronServerChannelCompat.GetConfig,
            (EmptyPayload _, CancellationToken cancellationToken) => GetConfigAsync());
        var apply = context.RegisterInvokeHandler(
            DahliaElectronServerChannelCompat.ApplyConfig,
            (ElectronServerChannelApplyPayload request, CancellationToken cancellationToken) =>
                ApplyConfigAsync(request, cancellationToken));
        var qr = context.RegisterInvokeHandler(
            DahliaElectronServerChannelCompat.GetQrPayload,
            (EmptyPayload _, CancellationToken cancellationToken) => GetQrPayloadAsync(cancellationToken));
        return new DisposableGroup(get, apply, qr);
    }

    /// <summary>
    /// Port of <c>getOrCreateCertificate</c> minus the minting: reuses the
    /// stored PEM pair when it still covers the current domains (chained with
    /// the stored CA like Electron). Minting a fresh CA/cert needs the
    /// <c>mkcert</c> tooling and the OS trust install (both deferred), so a
    /// missing or stale pair leaves TLS off and QR pairing fails closed with
    /// <c>ServerChannelQrNeedsTls</c>, exactly like Electron without
    /// <c>tlsConfig</c>.
    /// </summary>
    internal (string Cert, string Key)? TryResolveTls(DahliaServerChannelConfig config)
    {
        if (config.TlsConfig is null)
        {
            return null;
        }

        try
        {
            if (_userDataDir is null)
            {
                return null;
            }

            var (certPath, keyPath, caCertPath, _) =
                DahliaServerChannelConfigStore.GetCertificatePaths(_userDataDir);
            if (!File.Exists(certPath) || !File.Exists(keyPath))
            {
                return null;
            }

            var cert = File.ReadAllText(certPath);
            var key = File.ReadAllText(keyPath);
            var domains = DahliaServerChannelConfigStore.GetCertificateDomains(
                config.Hostname,
                Environment.GetEnvironmentVariable("SERVER_RUNTIME_HOSTNAME"),
                _localIPs());
            if (!DahliaServerChannelConfigStore.CertHasAllDomains(cert, domains))
            {
                return null;
            }

            var caCert = File.Exists(caCertPath) ? File.ReadAllText(caCertPath) : null;
            return (DahliaServerChannelConfigStore.WithCertificateChain(cert, caCert), key);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Where the PEM files live (the engine build passes the user data
    /// folder through the constructor). Plain .NET (tests) leaves it null
    /// unless set here, which leaves TLS unresolved without touching the
    /// engine.
    /// </summary>
    internal string? TlsUserDataDir
    {
        get => _userDataDir;
        set => _userDataDir = value;
    }

    internal (string Cert, string Key)? CurrentTls
    {
        get
        {
            lock (_guard)
            {
                return _tls;
            }
        }
    }

    private static ElectronServerChannelConfigPayload ToPayload(DahliaServerChannelConfig config)
    {
        return new ElectronServerChannelConfigPayload(config.TlsConfig, config.Hostname, config.AuthToken);
    }

    private static string? CanonicalTlsOrNull(JsonNode? tls)
    {
        return tls?.ToJsonString();
    }

    private void Log(string message)
    {
        _logger?.Invoke($"Dahlia server-channel: {message}");
    }

    public void Dispose()
    {
        lock (_guard)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _running = false;
        }

        _mutex.Dispose();
    }
}
