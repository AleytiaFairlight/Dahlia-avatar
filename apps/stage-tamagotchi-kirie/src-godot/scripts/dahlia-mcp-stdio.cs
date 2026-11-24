using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>One JSON-RPC error reply from an MCP server.</summary>
internal sealed class McpJsonRpcException(int code, string message, JsonNode? data) : Exception(message)
{
    public int Code { get; } = code;

    public JsonNode? Data { get; } = data;
}

/// <summary>
/// One running MCP server: a full paged tool catalog, tool calls, private
/// method requests, and teardown. The stdio connection below implements it
/// over a child process; tests substitute a fake.
/// </summary>
internal interface IMcpServerConnection : IDisposable
{
    int? Pid { get; }

    Task<IReadOnlyList<JsonObject>> ListToolsAsync(CancellationToken cancellationToken);

    Task<JsonObject> CallToolAsync(string toolName, JsonObject? arguments, JsonObject? meta, CancellationToken cancellationToken);

    Task<JsonObject> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken);

    string ReadStderrTail(int maxChars);

    Task CloseAsync();
}

/// <summary>
/// An MCP server running as a child process over stdio. Each line on stdout
/// is one JSON-RPC message; requests carry an id and complete the pending
/// call, server notifications are ignored, and server requests get a minimal
/// answer (<c>roots/list</c> reads empty, everything else reports the missing
/// capability instead of hanging the handshake).
///
/// Port of Electron's <c>StdioClientTransport</c> plus the <c>McpClient</c>
/// handshake in <c>src/main/services/airi/mcp-servers/index.ts</c>
/// (<c>createTransport</c>, <c>startServer</c>): spawn with the configured
/// command, args, env and cwd, drain stderr, run <c>initialize</c> then
/// <c>notifications/initialized</c>, and page <c>tools/list</c> to a complete
/// catalog. Sampling (<c>sampling/createMessage</c>) is answered as
/// unsupported: the Kirie host runs no model callback for servers.
/// </summary>
internal sealed class KirieMcpStdioConnection : IMcpServerConnection
{
    private const int StderrKeepChars = 65_536;
    private const int CloseGraceMs = 2_000;

    private readonly Process _process;
    private readonly StreamWriter _writer;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly CancellationTokenSource _readerLifetime = new();
    private readonly Task _readerLoop;
    private readonly StringBuilder _stderr = new();
    private readonly Lock _stderrGate = new();
    private readonly Action<string>? _log;
    private readonly string _serverName;
    private long _nextId;
    private bool _disposed;

    private KirieMcpStdioConnection(Process process, string serverName, Action<string>? log)
    {
        _process = process;
        _serverName = serverName;
        _log = log;
        _writer = process.StandardInput;
        _writer.AutoFlush = true;
        _reader = process.StandardOutput;
        _readerLoop = Task.Run(ReadLoopAsync);
    }

    public int? Pid
    {
        get
        {
            try
            {
                return _process.Id;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Spawns the server and finishes the MCP handshake. Throws when the
    /// command cannot start, the folder is missing, or the handshake fails.
    /// </summary>
    public static async Task<IMcpServerConnection> ConnectAsync(KirieMcpConnectRequest request, CancellationToken cancellationToken)
    {
        return await ConnectAsync(request, log: null, cancellationToken);
    }

    internal static async Task<IMcpServerConnection> ConnectAsync(
        KirieMcpConnectRequest request,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var config = request.Config;
        if (config.IsHttp)
            throw new InvalidOperationException($"MCP server \"{request.Name}\": HTTP transport is not supported in the Kirie host.");
        if (string.IsNullOrWhiteSpace(config.Command))
            throw new InvalidOperationException($"MCP server \"{request.Name}\": no command to run.");

        var startInfo = new ProcessStartInfo
        {
            FileName = config.Command,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in config.Args)
            startInfo.ArgumentList.Add(argument);
        if (!string.IsNullOrEmpty(config.Cwd))
        {
            if (!Directory.Exists(config.Cwd))
                throw new InvalidOperationException($"MCP server \"{request.Name}\": folder {config.Cwd} doesn't exist.");
            startInfo.WorkingDirectory = config.Cwd;
        }

        foreach (var (key, value) in config.Env)
            startInfo.Environment[key] = value;
        foreach (var (key, value) in request.ExtraEnv)
            startInfo.Environment[key] = value;

        Process process;
        try
        {
            process = new Process { StartInfo = startInfo };
            if (!process.Start())
                throw new InvalidOperationException($"MCP server \"{request.Name}\" couldn't start: {config.Command}.");
        }
        catch (Exception error) when (error is not InvalidOperationException and not OperationCanceledException)
        {
            throw new InvalidOperationException($"MCP server \"{request.Name}\" couldn't start: {error.Message}", error);
        }

        var connection = new KirieMcpStdioConnection(process, request.Name, log);
        try
        {
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is null)
                    return;
                lock (connection._stderrGate)
                {
                    connection._stderr.AppendLine(args.Data);
                    if (connection._stderr.Length > StderrKeepChars)
                        connection._stderr.Remove(0, connection._stderr.Length - StderrKeepChars);
                }
            };
            process.BeginErrorReadLine();

            await connection.RequestAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "stage-tamagotchi-kirie", ["version"] = request.ClientVersion },
            }, cancellationToken);
            await connection.NotifyAsync("notifications/initialized", null, cancellationToken);
            return connection;
        }
        catch
        {
            await connection.CloseAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<JsonObject>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var tools = await KirieMcpProtocol.CollectPagedToolsAsync(async (cursor, ct) =>
        {
            JsonObject parameters = cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor };
            var result = await RequestAsync("tools/list", parameters, ct);
            var page = new List<JsonObject>();
            if (result["tools"] is JsonArray array)
            {
                foreach (var tool in array)
                {
                    if (tool is JsonObject entry)
                        page.Add(entry);
                    else
                        throw new InvalidDataException($"MCP server \"{_serverName}\": tools/list returned a malformed tool.");
                }
            }
            else if (result["tools"] is not null)
            {
                throw new InvalidDataException($"MCP server \"{_serverName}\": tools/list returned malformed tools.");
            }

            return (page, result["nextCursor"]?.GetValue<string>());
        }, cancellationToken);
        return tools;
    }

    public Task<JsonObject> CallToolAsync(string toolName, JsonObject? arguments, JsonObject? meta, CancellationToken cancellationToken)
    {
        var parameters = new JsonObject
        {
            ["name"] = toolName,
            ["arguments"] = arguments?.DeepClone() ?? new JsonObject(),
        };
        if (meta is not null)
            parameters["_meta"] = meta.DeepClone();
        return RequestAsync("tools/call", parameters, cancellationToken);
    }

    public async Task<JsonObject> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var id = Interlocked.Increment(ref _nextId);
        var reply = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        using var registration = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(id, out var pending))
                pending.TrySetCanceled(cancellationToken);
        });

        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        if (parameters is not null)
            message["params"] = parameters;
        await WriteLineAsync(message.ToJsonString(), cancellationToken);
        return await reply.Task;
    }

    /// <summary>One notification (no id, no reply).</summary>
    public Task NotifyAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };
        if (parameters is not null)
            message["params"] = parameters;
        return WriteLineAsync(message.ToJsonString(), cancellationToken);
    }

    public string ReadStderrTail(int maxChars)
    {
        lock (_stderrGate)
        {
            var text = _stderr.ToString();
            return text.Length <= maxChars ? text : text[^maxChars..];
        }
    }

    /// <summary>
    /// Ends the server: closes stdin, waits briefly, then stops the tree the
    /// same way SSH and the network scan do (<c>DahliaProcessTrees.Stop</c>).
    /// Never throws.
    /// </summary>
    public async Task CloseAsync()
    {
        _readerLifetime.Cancel();
        try
        {
            _process.StandardInput.Close();
        }
        catch
        {
            // Already closed or never opened; the wait below still applies.
        }

        try
        {
            if (!_process.HasExited)
            {
                using var grace = new CancellationTokenSource(CloseGraceMs);
                try
                {
                    await _process.WaitForExitAsync(grace.Token);
                }
                catch (OperationCanceledException)
                {
                    DahliaProcessTrees.Stop(_process);
                    try
                    {
                        await _process.WaitForExitAsync(CancellationToken.None);
                    }
                    catch
                    {
                        // The tree is killed; whatever is left goes with the process.
                    }
                }
            }
        }
        catch
        {
            // An exited or reaped process needs no teardown.
        }

        try
        {
            await _readerLoop;
        }
        catch
        {
            // The loop only faults pending calls, which already carry the error.
        }

        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _readerLifetime.Cancel();
        }
        catch
        {
            // Cancelling twice is fine; teardown continues.
        }

        FailPending(new InvalidOperationException("The MCP connection closed."));
        try
        {
            _process.Dispose();
        }
        catch
        {
            // Disposal must never break the host.
        }

        try
        {
            _writeGate.Dispose();
            _readerLifetime.Dispose();
        }
        catch
        {
            // Disposal must never break the host.
        }
    }

    private async Task WriteLineAsync(string line, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await _writer.WriteLineAsync(line.AsMemory(), cancellationToken);
            await _writer.FlushAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_readerLifetime.IsCancellationRequested)
            {
                var line = await _reader.ReadLineAsync(_readerLifetime.Token);
                if (line is null)
                    break;
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                JsonObject message;
                try
                {
                    message = JsonNode.Parse(line) as JsonObject
                        ?? throw new InvalidDataException("not a JSON-RPC object");
                }
                catch (Exception error)
                {
                    _log?.Invoke($"MCP server \"{_serverName}\" sent a malformed line: {error.Message}");
                    continue;
                }

                OnMessage(message);
            }
        }
        catch (OperationCanceledException)
        {
            // CloseAsync owns the shutdown; pending calls are faulted below.
        }
        catch (Exception error)
        {
            _log?.Invoke($"MCP server \"{_serverName}\" output error: {error.Message}");
        }
        finally
        {
            FailPending(new InvalidOperationException("The MCP connection closed."));
        }
    }

    private void OnMessage(JsonObject message)
    {
        var id = message["id"];
        if (id is null)
            return;

        if (!_pending.TryRemove(IdKey(id), out var reply))
        {
            ReplyToServerRequest(message, id);
            return;
        }

        if (message["error"] is JsonObject error)
        {
            reply.TrySetException(new McpJsonRpcException(
                error["code"]?.GetValue<int>() ?? -32603,
                error["message"]?.GetValue<string>() ?? "The MCP server returned an error.",
                error["data"]?.DeepClone()));
            return;
        }

        reply.TrySetResult(message["result"] as JsonObject ?? new JsonObject());
    }

    private static long IdKey(JsonNode id)
    {
        try
        {
            return id.GetValue<long>();
        }
        catch
        {
            return -1;
        }
    }

    private void ReplyToServerRequest(JsonObject message, JsonNode id)
    {
        if (message["method"]?.GetValue<string>() is not string method)
            return;
        var reply = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.DeepClone(),
        };
        if (method == "roots/list")
            reply["result"] = new JsonObject { ["roots"] = new JsonArray() };
        else
            reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"The Kirie host does not support {method}." };
        _ = WriteLineAsync(reply.ToJsonString(), CancellationToken.None).ContinueWith(
            task => _log?.Invoke($"MCP server \"{_serverName}\" reply failed: {task.Exception?.Message}"),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private void FailPending(Exception error)
    {
        foreach (var (_, pending) in _pending)
            pending.TrySetException(error);
        _pending.Clear();
    }
}
