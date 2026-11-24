using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Model asset storage parity for the Kirie host: the file-based store with
/// staging installs, and the model-level download repository. A port of
/// Electron's <c>src/main/services/electron/model-asset-storage.ts</c>
/// (<c>FileModelAssetStorage</c>) and the repository in
/// <c>@proj-airi/stage-shared/model-assets</c>.
///
/// Differences from Electron:
/// - Electron streams through its own <c>net.fetch</c> with ofetch's retry
///   (one retry after a connection failure or a 408/409/425/429/500/502/503/504
///   status). Kirie retries once under the same conditions around an injected
///   fetcher; the default fetcher is a plain <c>HttpClient</c>.
/// - Aborting rethrows the abort reason, and a connection that breaks mid
///   transfer reports <c>network</c>, matching <c>readModelAssetChunk</c>.
/// - Marker, staging, and reclaim rules are identical: <c>installed.json</c>
///   pins <c>{revision, files}</c> sizes, installs land in a
///   <c>.download-*</c> directory that is renamed over the old revision, a
///   killed process's stale staging directories are cleaned on the next
///   install, and a release that pins a new revision reclaims the revisions
///   it supersedes.
/// </summary>
internal static class KirieModelAssetFailureReasons
{
    public const string Network = "network";
    public const string Server = "server";
    public const string Incomplete = "incomplete";
    public const string Unknown = "unknown";
}

internal sealed record KirieModelAssetFailure(
    string Reason,
    string Message,
    string? Host = null,
    int? Status = null);

/// <summary>
/// Thrown when a model file transfer fails, so the repository can report the
/// reason. A port of <c>ModelAssetDownloadError</c>.
/// </summary>
internal sealed class KirieModelAssetDownloadException : Exception
{
    public KirieModelAssetDownloadException(string reason, string url, int? status = null, Exception? cause = null)
        : base(Describe(reason, url, status, cause), cause)
    {
        Reason = reason;
        Status = status;
        Host = new Uri(url).Host;
    }

    public string Reason { get; }
    public string Host { get; }
    public int? Status { get; }

    private static string Describe(string reason, string url, int? status, Exception? cause)
    {
        var host = new Uri(url).Host;
        return reason switch
        {
            KirieModelAssetFailureReasons.Network => $"Could not connect to {host}: {cause?.Message ?? "unknown error"}. {url}",
            KirieModelAssetFailureReasons.Server => $"{host} answered with HTTP {status}. {url}",
            KirieModelAssetFailureReasons.Incomplete => $"The transfer from {host} ended early. {url}",
            _ => $"Model asset download failed. {url}",
        };
    }
}

/// <summary>
/// One downloaded model file: the status, the announced length when the host
/// sent one, and the body stream. Implemented by the HTTP fetcher; faked in
/// tests.
/// </summary>
internal sealed record KirieModelAssetFileResponse(
    int StatusCode,
    long? ContentLength,
    Stream Body);

internal interface IKirieModelAssetFetcher
{
    Task<KirieModelAssetFileResponse> FetchAsync(string url, CancellationToken cancellationToken);
}

internal sealed class KirieHttpModelAssetFetcher(HttpClient client) : IKirieModelAssetFetcher
{
    public async Task<KirieModelAssetFileResponse> FetchAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var memory = new MemoryStream();
        await response.Content.CopyToAsync(memory, cancellationToken);
        memory.Position = 0;
        return new KirieModelAssetFileResponse(
            (int)response.StatusCode,
            response.Content.Headers.ContentLength,
            memory);
    }
}

/// <summary>
/// Stores complete model versions under the app user data directory. Owns no
/// threads; callers serialize installs per model through the repository.
/// </summary>
internal sealed class KirieModelAssetStorage
{
    public const string StagingPrefix = ".download-";
    public const string MarkerFileName = "installed.json";

    private static readonly HashSet<int> RetryableStatuses =
    [
        408, 409, 425, 429, 500, 502, 503, 504,
    ];

    private readonly string _directory;
    private readonly IKirieModelAssetFetcher _fetcher;

    internal IKirieModelAssetFetcher Fetcher => _fetcher;

    public KirieModelAssetStorage(string directory, IKirieModelAssetFetcher fetcher)
    {
        _directory = directory;
        _fetcher = fetcher;
    }

    public string ModelDirectory(KirieModelAssetEntry model)
    {
        return Path.Combine(_directory, Encode(model.Id), Encode(model.Revision));
    }

    public async Task<bool> HasAsync(KirieModelAssetEntry model, CancellationToken cancellationToken = default)
    {
        var directory = ModelDirectory(model);
        JsonObject? marker;
        try
        {
            marker = JsonNode.Parse(await File.ReadAllTextAsync(
                Path.Combine(directory, MarkerFileName), cancellationToken)) as JsonObject;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return false;
        }

        if (marker?["revision"]?.GetValue<string>() != model.Revision)
        {
            return false;
        }

        if (marker["files"] is not JsonObject sizes || sizes.Count != model.Files.Length)
        {
            return false;
        }

        foreach (var file in model.Files)
        {
            long size;
            try
            {
                size = new FileInfo(Path.Combine(directory, file.Name)).Length;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }

            if (size == 0 || sizes[file.Name]?.GetValue<long>() != size)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Downloads every file into a staging directory, then publishes the
    /// pair atomically. Reports <c>(file, loaded, total)</c> progress per
    /// chunk, like Electron's <c>onProgress</c>.
    /// </summary>
    public async Task InstallAsync(
        KirieModelAssetEntry model,
        Action<string, long, long?> onProgress,
        CancellationToken cancellationToken = default)
    {
        var parent = Path.Combine(_directory, Encode(model.Id));
        Directory.CreateDirectory(parent);
        // A killed process leaves its staging directory behind. The repository
        // runs one download per model, so any staging directory here is stale.
        foreach (var entry in Directory.GetDirectories(parent, StagingPrefix + "*"))
        {
            Directory.Delete(entry, recursive: true);
        }

        var temporary = Path.Combine(parent, StagingPrefix + Encode(model.Revision));
        if (Directory.Exists(temporary))
        {
            Directory.Delete(temporary, recursive: true);
        }

        Directory.CreateDirectory(temporary);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        try
        {
            foreach (var file in model.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = await FetchWithRetryAsync(file.Url, cancellationToken);
                if (response.StatusCode is < 200 or >= 300)
                {
                    response.Body.Dispose();
                    throw new KirieModelAssetDownloadException(
                        KirieModelAssetFailureReasons.Server, file.Url, response.StatusCode);
                }

                using (response.Body)
                {
                    var path = Path.Combine(temporary, file.Name);
                    using var handle = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    var buffer = new byte[65536];
                    var loaded = 0L;
                    while (true)
                    {
                        int read;
                        try
                        {
                            read = await response.Body.ReadAsync(buffer, cancellationToken);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception error)
                        {
                            throw new KirieModelAssetDownloadException(
                                KirieModelAssetFailureReasons.Network, file.Url, cause: error);
                        }

                        if (read == 0)
                        {
                            break;
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        await handle.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        loaded += read;
                        onProgress(file.Name, loaded, response.ContentLength);
                    }

                    await handle.FlushAsync(cancellationToken);
                    if (loaded == 0
                        || (response.ContentLength is { } total && loaded != total))
                    {
                        throw new KirieModelAssetDownloadException(
                            KirieModelAssetFailureReasons.Incomplete, file.Url);
                    }

                    sizes[file.Name] = loaded;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(
                Path.Combine(temporary, MarkerFileName),
                JsonSerializer.Serialize(new { revision = model.Revision, files = sizes }) + "\n",
                cancellationToken);
            var installed = ModelDirectory(model);
            if (Directory.Exists(installed))
            {
                Directory.Delete(installed, recursive: true);
            }

            Directory.Move(temporary, installed);
            // A release can pin a new revision. Reclaim the revisions it supersedes.
            foreach (var entry in Directory.GetDirectories(parent))
            {
                if (Path.GetFileName(entry) != Encode(model.Revision))
                {
                    Directory.Delete(entry, recursive: true);
                }
            }
        }
        finally
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
    }

    /// <summary>Opens an installed model file for the protocol handler.</summary>
    public Task<Stream> OpenAsync(KirieModelAssetEntry model, string file, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!model.Files.Any(candidate => candidate.Name == file))
        {
            throw new FileNotFoundException($"Model {model.Id} has no file {file}.");
        }

        Stream stream = new FileStream(
            Path.Combine(ModelDirectory(model), file), FileMode.Open, FileAccess.Read, FileShare.Read);
        return Task.FromResult(stream);
    }

    /// <summary>Removes every stored revision of the model.</summary>
    public Task RemoveAsync(KirieModelAssetEntry model)
    {
        var directory = Path.Combine(_directory, Encode(model.Id));
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Fetches one model file, retrying once after a connection failure or a
    /// retryable host status (408/409/425/429/500/502/503/504), like ofetch.
    /// A 404 is never retried; aborts rethrow the abort reason.
    /// </summary>
    private async Task<KirieModelAssetFileResponse> FetchWithRetryAsync(string url, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            KirieModelAssetFileResponse response;
            try
            {
                response = await _fetcher.FetchAsync(url, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                if (attempt == 0)
                {
                    continue;
                }

                throw new KirieModelAssetDownloadException(
                    KirieModelAssetFailureReasons.Network, url, cause: error);
            }

            if (attempt == 0 && response.StatusCode != 404 && RetryableStatuses.Contains(response.StatusCode))
            {
                response.Body.Dispose();
                continue;
            }

            return response;
        }
    }

    private static string Encode(string value)
    {
        return Uri.EscapeDataString(value);
    }
}

/// <summary>
/// Owns model-level download, status, and cancellation. A port of
/// <c>ModelAssetRepository</c>: bundled models need no download, downloads
/// coalesce per id with a waiter count, canceling the last waiter aborts the
/// transfer, and statuses broadcast to every subscriber (each open window in
/// Electron).
/// </summary>
internal sealed class KirieModelAssetRepository : IDisposable
{
    private sealed class Download
    {
        public required CancellationTokenSource Controller { get; init; }
        public required Task Task { get; set; }
        public int Waiters;
    }

    private readonly Dictionary<string, KirieModelAssetEntry> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KirieModelAssetStatusPayload> _statuses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Download> _downloads = new(StringComparer.Ordinal);
    private readonly HashSet<Action<KirieModelAssetStatusPayload>> _listeners = [];
    private readonly KirieModelAssetStorage _storage;
    private bool _disposed;

    public KirieModelAssetRepository(IEnumerable<KirieModelAssetEntry> models, KirieModelAssetStorage storage)
    {
        _storage = storage;
        foreach (var model in models)
        {
            if (!_models.TryAdd(model.Id, model))
            {
                throw new ArgumentException($"Duplicate model asset ID: {model.Id}.");
            }

            KirieSherpawAssets.ValidateCatalog([model]);
            _statuses[model.Id] = new KirieModelAssetStatusPayload(
                model.Id,
                model.Revision,
                model.Source == "bundled" ? "bundled" : "unknown");
        }
    }

    public IDisposable Subscribe(Action<KirieModelAssetStatusPayload> listener)
    {
        _listeners.Add(listener);
        return new KirieSubscription(_listeners, listener);
    }

    public IReadOnlyList<KirieModelAssetStatusPayload> List()
    {
        return _statuses.Values.ToList();
    }

    public async Task<KirieModelAssetStatusPayload> InspectAsync(string id, CancellationToken cancellationToken = default)
    {
        var model = RequireModel(id);
        if (model.Source == "bundled" || _downloads.ContainsKey(id))
        {
            return RequireStatus(id);
        }

        var installed = await _storage.HasAsync(model, cancellationToken);
        if (_downloads.ContainsKey(id))
        {
            return RequireStatus(id);
        }

        if (!installed && RequireStatus(id).State == "error")
        {
            return RequireStatus(id);
        }

        return Update(id, RequireStatus(id) with
        {
            State = installed ? "installed" : "missing",
            Progress = null,
            Error = null,
        });
    }

    public async Task EnsureAvailableAsync(string id, CancellationToken callerToken = default)
    {
        var model = RequireModel(id);
        if (model.Source == "bundled")
        {
            return;
        }

        callerToken.ThrowIfCancellationRequested();
        // A canceled install may still be cleaning its temporary files. Wait
        // for it before deciding, as the repository does.
        if (_downloads.TryGetValue(id, out var running) && running.Controller.IsCancellationRequested)
        {
            try
            {
                await running.Task;
            }
            catch
            {
            }
        }

        if (!_downloads.TryGetValue(id, out var active))
        {
            var controller = new CancellationTokenSource();
            var task = InstallAsync(model, controller.Token);
            active = new Download { Controller = controller, Task = task, Waiters = 0 };
            _downloads[id] = active;
            _ = task.ContinueWith(
                _ =>
                {
                    _downloads.Remove(id);
                    controller.Dispose();
                },
                TaskScheduler.Default);
        }

        Interlocked.Increment(ref active.Waiters);
        try
        {
            if (callerToken.CanBeCanceled)
            {
                var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var abort = callerToken.Register(() => canceled.TrySetResult(true));
                var finished = await Task.WhenAny(active.Task, canceled.Task);
                if (finished == canceled.Task)
                {
                    callerToken.ThrowIfCancellationRequested();
                }
            }

            await active.Task;
        }
        finally
        {
            if (Interlocked.Decrement(ref active.Waiters) == 0 && _downloads.GetValueOrDefault(id) == active)
            {
                active.Controller.Cancel();
            }
        }
    }

    /// <summary>
    /// Cancels a running download and waits for its cleanup. A no-op when
    /// nothing runs, as in the repository's <c>cancel</c>.
    /// </summary>
    public async Task CancelAsync(string id)
    {
        RequireModel(id);
        if (!_downloads.TryGetValue(id, out var active))
        {
            return;
        }

        active.Controller.Cancel();
        try
        {
            await active.Task;
        }
        catch
        {
            // The aborted install leaves no complete model to expose.
        }
    }

    /// <summary>
    /// Cancels a running download. Returns false when nothing runs.
    /// </summary>
    public bool Cancel(string id)
    {
        RequireModel(id);
        if (!_downloads.TryGetValue(id, out var active))
        {
            return false;
        }

        active.Controller.Cancel();
        return true;
    }

    public async Task RemoveAsync(string id)
    {
        var model = RequireModel(id);
        if (model.Source == "bundled")
        {
            throw new InvalidOperationException($"Bundled model assets cannot be removed: {id}.");
        }

        await CancelAsync(id);
        await _storage.RemoveAsync(model);
        Update(id, RequireStatus(id) with
        {
            State = "missing",
            Progress = null,
            Error = null,
        });
    }

    /// <summary>Cancels active downloads and removes every stored model.</summary>
    public async Task ClearAsync()
    {
        var active = _downloads.Values.ToArray();
        foreach (var download in active)
        {
            download.Controller.Cancel();
        }

        // The canceled transfers leave no installed model, so their errors do not matter here.
        foreach (var download in active)
        {
            try
            {
                await download.Task;
            }
            catch
            {
            }
        }

        await _storage.ClearAsync();
        foreach (var model in _models.Values)
        {
            if (model.Source == "remote")
            {
                Update(model.Id, RequireStatus(model.Id) with
                {
                    State = "missing",
                    Progress = null,
                    Error = null,
                });
            }
        }
    }

    /// <summary>
    /// Opens an installed model file. Bundled files stream from their URL;
    /// remote files download first, as in the repository's <c>open</c>.
    /// </summary>
    public async Task<Stream> OpenAsync(string id, string file, CancellationToken cancellationToken = default)
    {
        var model = RequireModel(id);
        if (!model.Files.Any(candidate => candidate.Name == file))
        {
            throw new ArgumentException($"Unknown model asset file: {id}/{file}.", nameof(file));
        }

        if (model.Source == "bundled")
        {
            var response = await _storage.Fetcher.FetchAsync(
                model.Files.First(candidate => candidate.Name == file).Url, cancellationToken);
            return response.Body;
        }

        await EnsureAvailableAsync(id, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return await _storage.OpenAsync(model, file, cancellationToken);
    }

    private async Task InstallAsync(KirieModelAssetEntry model, CancellationToken cancellationToken)
    {
        try
        {
            if (await _storage.HasAsync(model, cancellationToken))
            {
                Update(model.Id, new KirieModelAssetStatusPayload(model.Id, model.Revision, "installed"));
                return;
            }

            Update(model.Id, RequireStatus(model.Id) with { State = "downloading", Progress = null, Error = null });
            await _storage.InstallAsync(
                model,
                (file, loaded, total) => Update(model.Id, RequireStatus(model.Id) with
                {
                    State = "downloading",
                    Progress = new KirieModelAssetProgressPayload(file, loaded, total),
                }),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!await _storage.HasAsync(model, cancellationToken))
            {
                throw new InvalidOperationException($"Model assets were not committed: {model.Id}.");
            }

            Update(model.Id, new KirieModelAssetStatusPayload(model.Id, model.Revision, "installed"));
        }
        catch (OperationCanceledException)
        {
            Update(model.Id, RequireStatus(model.Id) with { State = "missing", Progress = null });
            throw;
        }
        catch (Exception error)
        {
            Update(model.Id, RequireStatus(model.Id) with
            {
                State = "error",
                Error = FailureFrom(error),
            });
            throw;
        }
    }

    private static KirieModelAssetFailurePayload FailureFrom(Exception error)
    {
        var message = string.IsNullOrEmpty(error.Message) ? "Model download failed" : error.Message;
        if (error is KirieModelAssetDownloadException download)
        {
            return new KirieModelAssetFailurePayload(download.Reason, download.Host, download.Status, message);
        }

        return new KirieModelAssetFailurePayload(KirieModelAssetFailureReasons.Unknown, null, null, message);
    }

    private KirieModelAssetEntry RequireModel(string id)
    {
        if (!_models.TryGetValue(id, out var model))
        {
            throw new ArgumentException($"Unknown model asset: {id}.", nameof(id));
        }

        return model;
    }

    private KirieModelAssetStatusPayload RequireStatus(string id)
    {
        return _statuses[id];
    }

    private KirieModelAssetStatusPayload Update(string id, KirieModelAssetStatusPayload status)
    {
        _statuses[id] = status;
        foreach (var listener in _listeners.ToArray())
        {
            listener(status);
        }

        return status;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var download in _downloads.Values)
        {
            download.Controller.Cancel();
            download.Controller.Dispose();
        }

        _downloads.Clear();
        _listeners.Clear();
    }

    private sealed class KirieSubscription(
        HashSet<Action<KirieModelAssetStatusPayload>> listeners,
        Action<KirieModelAssetStatusPayload> listener) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            listeners.Remove(listener);
        }
    }
}
