using System.Net;
using System.Net.Sockets;

/// <summary>Runtime address of a started local HTTP server.</summary>
internal sealed record AiriLocalHttpServerAddress(string Host, int Port)
{
    public string BaseUrl => $"http://{Host}:{Port}";
}

/// <summary>
/// Reusable local HTTP server lifecycle around an <see cref="HttpListener"/>.
///
/// Port of Electron's <c>src/main/services/airi/http-server/server.ts</c>
/// (<c>createH3Server</c>): the same host default (<c>127.0.0.1</c>), the same
/// free-port assignment when no port is given, and the same idempotent
/// start/stop with serialized lifecycle and runtime address getter.
///
/// Differences from Electron:
/// - The h3 <c>app</c> is replaced by a request handler delegate: the host
///   has no h3, so modules (the static asset service) handle
///   <see cref="HttpListenerContext"/> values directly.
/// - <c>get-port-please</c> is replaced by a loopback <see cref="TcpListener"/>
///   probe: bind port 0, read the assigned port, release it, then listen.
/// - <c>silent: true</c> is the default shape here too: lifecycle notes go to
///   the optional <c>logger</c> (Main passes <c>GD.Print</c>), and nothing is
///   logged when it is null, keeping the library testable outside the engine.
/// - <c>HttpListener.Start</c> is synchronous, so unlike srvx there is no
///   "close before listening" window: once <c>StartAsync</c> returns, the
///   listener is listening.
/// - On Windows, http.sys listeners need a URL reservation for the loopback
///   prefix when the host runs unelevated; a reservation failure surfaces
///   from <c>StartAsync</c> and leaves no address, same as a failed
///   <c>serve</c> in Electron.
/// </summary>
internal sealed class AiriLocalHttpServer : IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly Func<HttpListenerContext, Task> _handler;
    private readonly Action<string>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _addressGate = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private AiriLocalHttpServerAddress? _address;
    private bool _disposed;

    public AiriLocalHttpServer(
        Func<HttpListenerContext, Task> handler,
        string host = "127.0.0.1",
        int port = 0,
        Action<string>? logger = null)
    {
        _handler = handler;
        _host = host;
        _port = port;
        _logger = logger;
    }

    public AiriLocalHttpServerAddress? GetAddress()
    {
        lock (_addressGate)
        {
            return _address;
        }
    }

    public async Task<AiriLocalHttpServerAddress> StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_addressGate)
            {
                if (_address is not null)
                {
                    return _address;
                }
            }

            var port = _port != 0 ? _port : PickFreePort(_host);
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{_host}:{port}/");
            listener.Start();

            var loopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _listener = listener;
            _loopCts = loopCts;
            _loopTask = Task.Run(() => ServeLoopAsync(listener, loopCts.Token), CancellationToken.None);

            var address = new AiriLocalHttpServerAddress(_host, port);
            lock (_addressGate)
            {
                _address = address;
            }

            _logger?.Invoke($"Airi local HTTP server listening on {address.BaseUrl}.");
            return address;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Task? loopTask;
            lock (_addressGate)
            {
                _address = null;
                loopTask = _loopTask;
                _loopTask = null;
            }

            try
            {
                _loopCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            // Stopping the listener releases the pending GetContextAsync, so
            // the serve loop below exits on its own.
            try
            {
                _listener?.Stop();
            }
            catch (ObjectDisposedException)
            {
            }

            _listener?.Close();
            _listener = null;

            if (loopTask is not null)
            {
                try
                {
                    await loopTask.ConfigureAwait(false);
                }
                catch (Exception error) when (error is OperationCanceledException
                    or HttpListenerException
                    or ObjectDisposedException)
                {
                }
            }

            try
            {
                _loopCts?.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }

            _loopCts = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopAsync().GetAwaiter().GetResult();
        _gate.Dispose();
    }

    private async Task ServeLoopAsync(HttpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(context), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context)
    {
        try
        {
            await _handler(context).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _logger?.Invoke($"Airi local HTTP server request failed: {error.Message}");
            try
            {
                var response = context.Response;
                response.StatusCode = 500;
                response.ContentType = "text/plain; charset=utf-8";
                var body = System.Text.Encoding.UTF8.GetBytes(AiriHttpError.DefaultHttpMessage(500));
                response.ContentLength64 = body.Length;
                await response.OutputStream.WriteAsync(body).ConfigureAwait(false);
            }
            catch
            {
            }
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch
            {
            }
        }
    }

    private static int PickFreePort(string host)
    {
        if (!IPAddress.TryParse(host, out var address))
        {
            address = IPAddress.Loopback;
        }

        using var probe = new TcpListener(address, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
