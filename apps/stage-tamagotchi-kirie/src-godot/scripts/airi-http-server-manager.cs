/// <summary>
/// Shared lifecycle contract for AIRI local HTTP sub-servers.
///
/// Port of Electron's
/// <c>src/main/services/airi/http-server/server-manager/types.ts</c>
/// (<c>ServerManager</c>): <c>key</c> names the sub-server, <c>StartAsync</c>
/// is idempotent, <c>StopAsync</c> is safe to call after a partial startup.
/// </summary>
internal interface IAiriServerManager
{
    string Key { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Ordered lifecycle manager for AIRI local HTTP servers.
///
/// Port of Electron's
/// <c>src/main/services/airi/http-server/server-manager/index.ts</c>
/// (<c>createHttpServerManager</c>): the server list order defines startup
/// order, shutdown runs in reverse startup order, and concurrent start/stop
/// calls are serialized. <c>async-mutex</c> is replaced by a
/// <see cref="SemaphoreSlim"/> gate; like Electron, a failed start leaves
/// the manager unstarted and a stop after a partial startup still runs.
/// </summary>
internal sealed class AiriHttpServerManager
{
    private readonly IReadOnlyList<IAiriServerManager> _servers;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _started;

    public AiriHttpServerManager(IEnumerable<IAiriServerManager> servers)
    {
        _servers = servers.ToArray();
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_started)
            {
                return;
            }

            foreach (var server in _servers)
            {
                await server.StartAsync(cancellationToken).ConfigureAwait(false);
            }

            _started = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_started)
            {
                return;
            }

            for (var index = _servers.Count - 1; index >= 0; index--)
            {
                await _servers[index].StopAsync(cancellationToken).ConfigureAwait(false);
            }

            _started = false;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// Composes AIRI local HTTP servers behind one lifecycle service.
///
/// Port of Electron's <c>src/main/services/airi/http-server/index.ts</c>
/// (<c>setupBuiltInServer</c>): the optional auth server starts first, then
/// the static asset server, then any extra servers, all behind the ordered
/// manager above.
/// </summary>
internal static class AiriBuiltInServer
{
    public static AiriHttpServerManager Create(
        IAiriServerManager? authServer = null,
        IAiriServerManager? staticAssetServer = null,
        IEnumerable<IAiriServerManager>? servers = null)
    {
        var ordered = new List<IAiriServerManager>();
        if (authServer is not null)
        {
            ordered.Add(authServer);
        }

        if (staticAssetServer is not null)
        {
            ordered.Add(staticAssetServer);
        }

        if (servers is not null)
        {
            ordered.AddRange(servers);
        }

        return new AiriHttpServerManager(ordered);
    }
}
