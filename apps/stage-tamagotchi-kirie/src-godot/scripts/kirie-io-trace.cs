using System.Text.Json;
using System.Text.Json.Nodes;
using Eventa;

/// <summary>
/// In-host IO-trace hub: receives every window's trace records in one place.
/// Port of Electron's <c>io-trace-hub/index.ts</c> (<c>IOTraceHub</c>): the
/// same lifecycle (collecting setting with persisted intent, 1 s upkeep
/// tick, idempotent start/dispose), the same subscriber contract (backlog,
/// then <c>caughtUp</c>, then live records), the same wanted-tracks
/// projection, and flight dumps on failed or overdue spans even while
/// recording is off.
/// The Electron <c>TraceCollector</c> (series compaction, per-track
/// indexing, trace clocks) has no Kirie equivalent yet, so this hub keeps
/// a bounded record buffer with the same eviction inputs (max bytes, max
/// age) and the same pinned set while collecting is off (live sources,
/// open spans, definitions). Feed envelopes reuse the trace-kit shapes
/// (<c>{kind:'record',record}</c>, <c>{kind:'caughtUp'}</c>,
/// <c>source.lost</c>) so future viewers keep working.
/// No engine calls; safe under the test harness.
/// </summary>
internal sealed class KirieIoTraceHub : IDisposable
{
    public const long DefaultMaxBytes = 8L * 1024 * 1024;
    public const long DefaultMaxAgeMs = 5L * 60 * 1000;
    private const int TickIntervalMs = 1000;

    private sealed record BufferedRecord(JsonElement Record, string Source, string Track, string Type, long Bytes, long ReceivedAt);

    internal sealed class Viewer
    {
        public required Action<List<JsonElement>> Send { get; init; }
        public required JsonElement Tracks { get; set; }

        public bool Matches(JsonElement envelope)
        {
            return IsCaughtUp(envelope) || MatchesTrack(TrackOf(envelope), Tracks);
        }
    }

    /// <summary>One viewer subscription; tracks can change without resubscribing.</summary>
    internal sealed class KirieViewerSubscription : IDisposable
    {
        private readonly KirieIoTraceHub _hub;
        private readonly Viewer _viewer;
        private bool _disposed;

        internal KirieViewerSubscription(KirieIoTraceHub hub, Viewer viewer)
        {
            _hub = hub;
            _viewer = viewer;
        }

        public void SetTracks(JsonElement tracks)
        {
            lock (_hub._mutex)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _viewer.Tracks = tracks;
                _hub.UpdateWantedLocked();
            }
        }

        public void Dispose()
        {
            lock (_hub._mutex)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _hub._viewers.Remove(_viewer);
                _hub.UpdateWantedLocked();
            }
        }
    }

    private readonly Lock _mutex = new();
    private readonly List<BufferedRecord> _buffer = [];
    private readonly Dictionary<string, long> _liveSources = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openSpans = new(StringComparer.Ordinal);
    private readonly List<Viewer> _viewers = [];
    private readonly List<Action<List<JsonElement>>> _flightDumpListeners = [];
    private readonly List<Action<JsonElement>> _wantedListeners = [];
    private readonly Func<long> _now;
    private readonly Action<bool> _setStoredCollecting;
    private Timer? _timer;
    private bool _disposed;
    private int _late;
    private int _dropped;
    private JsonElement _wanted = JsonDocument.Parse("[]").RootElement.Clone();

    public KirieIoTraceHub(
        Func<bool> getStoredCollecting,
        Action<bool> setStoredCollecting,
        Func<long>? now = null,
        long maxBytes = DefaultMaxBytes,
        long maxAgeMs = DefaultMaxAgeMs)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        MaxBytes = maxBytes;
        MaxAgeMs = maxAgeMs;
        Collecting = getStoredCollecting();
    }

    public bool Collecting { get; private set; }

    public long MaxBytes { get; }

    public long MaxAgeMs { get; }

    public string TraceClock => "mono:kirie-host";

    public void Start()
    {
        lock (_mutex)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _timer ??= new Timer(_ => Tick(), null, TickIntervalMs, TickIntervalMs);
        }
    }

    public KirieIoTraceHubStatePayload GetState()
    {
        lock (_mutex)
        {
            long bytes = 0;
            foreach (var record in _buffer)
            {
                bytes += record.Bytes;
            }

            return new KirieIoTraceHubStatePayload(Collecting, _buffer.Count, bytes, MaxBytes, MaxAgeMs, _late, _dropped);
        }
    }

    public KirieIoTraceHubStatePayload SetCollecting(bool collecting)
    {
        lock (_mutex)
        {
            Collecting = collecting;
            if (!collecting)
            {
                EvictLocked(keepPinnedOnly: true);
            }

            _setStoredCollecting(collecting);
        }

        return GetState();
    }

    /// <summary>
    /// Validates and ingests one window's records. Returns the sources of
    /// the valid records, so the caller can map the window to its sources.
    /// </summary>
    public List<string> Ingest(IReadOnlyList<JsonElement> records)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        var messages = new List<(JsonElement Envelope, string Track)>();
        lock (_mutex)
        {
            foreach (var record in records)
            {
                if (!TryReadRecord(record, out var source, out var track, out var type))
                {
                    _dropped += 1;
                    continue;
                }

                sources.Add(source);
                _liveSources[source] = _now();
                if (StringComparer.Ordinal.Equals(type, "source.started"))
                {
                    _liveSources[source] = _now();
                }

                if (StringComparer.Ordinal.Equals(type, "span.begin") && TryReadSpanId(record, out var beginSpan))
                {
                    _openSpans.Add($"{source}\0{beginSpan}");
                }

                var envelope = WrapRecord(record);
                if (Collecting)
                {
                    _buffer.Add(new BufferedRecord(record.Clone(), source, track, type, record.GetRawText().Length, _now()));
                }
                else if (IsPinned(type))
                {
                    _buffer.Add(new BufferedRecord(record.Clone(), source, track, type, record.GetRawText().Length, _now()));
                }
                else
                {
                    _late += 1;
                }

                messages.Add((envelope, track));
                if (StringComparer.Ordinal.Equals(type, "span.end"))
                {
                    if (TryReadSpanId(record, out var endSpan))
                    {
                        _openSpans.Remove($"{source}\0{endSpan}");
                    }

                    if (IsFailedSpan(record))
                    {
                        EmitFlightDumpLocked(record, "error");
                    }
                }
            }

            EvictLocked(keepPinnedOnly: false);
            foreach (var viewer in _viewers)
            {
                var matching = messages.Where(message => viewer.Matches(message.Envelope)).Select(message => message.Envelope).ToList();
                if (matching.Count > 0)
                {
                    viewer.Send(matching);
                }
            }
        }

        return [.. sources];
    }

    /// <summary>A window closed or crashed. Its live epoch is lost unless it stopped first.</summary>
    public void CloseSource(string source)
    {
        List<Viewer> viewers;
        JsonElement lost;
        lock (_mutex)
        {
            _liveSources.Remove(source);
            lost = JsonDocument.Parse(
                JsonSerializer.Serialize(new { type = "source.lost", reason = "ipc-closed", source })).RootElement.Clone();
            if (Collecting)
            {
                _buffer.Add(new BufferedRecord(lost, source, string.Empty, "source.lost", lost.GetRawText().Length, _now()));
            }

            viewers = [.. _viewers];
        }

        var envelope = WrapRecord(lost);
        foreach (var viewer in viewers.Where(viewer => viewer.Matches(envelope)))
        {
            viewer.Send([envelope]);
        }
    }

    /// <summary>A clock ping counts as a heartbeat of its source.</summary>
    public void Touch(string source)
    {
        lock (_mutex)
        {
            if (_liveSources.ContainsKey(source))
            {
                _liveSources[source] = _now();
            }
        }
    }

    /// <summary>The system resumed; writes a discontinuity like the Electron hub.</summary>
    public void MarkResume()
    {
        lock (_mutex)
        {
            if (Collecting)
            {
                var record = JsonDocument.Parse(
                    JsonSerializer.Serialize(new { type = "clock.discontinuity", reason = "resume" })).RootElement.Clone();
                _buffer.Add(new BufferedRecord(record, "host:kirie", string.Empty, "clock.discontinuity", record.GetRawText().Length, _now()));
            }
        }
    }

    /// <summary>
    /// Adds a viewer: it receives the backlog first, then a
    /// <c>caughtUp</c> marker, then each later matching message.
    /// </summary>
    public KirieViewerSubscription Subscribe(Action<List<JsonElement>> send, JsonElement tracks)
    {
        var viewer = new Viewer { Send = send, Tracks = tracks };
        List<JsonElement> backlog;
        KirieViewerSubscription subscription;
        lock (_mutex)
        {
            backlog = _buffer.Where(record => MatchesTrack(record.Track, tracks)).Select(record => WrapRecord(record.Record)).ToList();
            _viewers.Add(viewer);
            UpdateWantedLocked();
            subscription = new KirieViewerSubscription(this, viewer);
        }

        backlog.Add(JsonDocument.Parse("""{"kind":"caughtUp"}""").RootElement);
        send(backlog);
        return subscription;
    }

    /// <summary>Calls <c>listener</c> with the buffer around each failed or overdue span.</summary>
    public IDisposable OnFlightDump(Action<List<JsonElement>> listener)
    {
        lock (_mutex)
        {
            _flightDumpListeners.Add(listener);
        }

        return new KirieDisposeAction(() =>
        {
            lock (_mutex)
            {
                _flightDumpListeners.Remove(listener);
            }
        });
    }

    public JsonElement WantedTracks
    {
        get
        {
            lock (_mutex)
            {
                return _wanted;
            }
        }
    }

    public IDisposable OnWantedChange(Action<JsonElement> listener)
    {
        lock (_mutex)
        {
            _wantedListeners.Add(listener);
            listener(_wanted);
        }

        return new KirieDisposeAction(() =>
        {
            lock (_mutex)
            {
                _wantedListeners.Remove(listener);
            }
        });
    }

    public void Tick()
    {
        lock (_mutex)
        {
            if (_disposed)
            {
                return;
            }

            EvictLocked(keepPinnedOnly: false);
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
            _timer?.Dispose();
            _timer = null;
            _viewers.Clear();
        }
    }

    private void EvictLocked(bool keepPinnedOnly)
    {
        var cutoff = _now() - MaxAgeMs;
        _buffer.RemoveAll(record => record.ReceivedAt < cutoff && (!IsPinned(record.Type) || keepPinnedOnly));
        if (keepPinnedOnly)
        {
            _buffer.RemoveAll(record => !IsPinned(record.Type));
        }

        long bytes = 0;
        foreach (var record in _buffer)
        {
            bytes += record.Bytes;
        }

        var index = 0;
        while (bytes > MaxBytes && index < _buffer.Count)
        {
            if (IsPinned(_buffer[index].Type) && keepPinnedOnly)
            {
                index += 1;
                continue;
            }

            bytes -= _buffer[index].Bytes;
            _buffer.RemoveAt(index);
        }
    }

    private void EmitFlightDumpLocked(JsonElement failedSpan, string reason)
    {
        _ = reason;
        var window = _buffer.TakeLast(200).Select(record => record.Record).ToList();
        window.Add(failedSpan);
        foreach (var listener in _flightDumpListeners.ToList())
        {
            listener(window);
        }
    }

    private void UpdateWantedLocked()
    {
        var union = new HashSet<string>(StringComparer.Ordinal);
        var all = false;
        foreach (var viewer in _viewers)
        {
            if (WantsAllTracks(viewer.Tracks))
            {
                all = true;
                break;
            }

            foreach (var track in ListedTracks(viewer.Tracks))
            {
                union.Add(track);
            }
        }

        _wanted = all
            ? JsonDocument.Parse("\"*\"").RootElement.Clone()
            : JsonDocument.Parse(JsonSerializer.Serialize(union.OrderBy(track => track, StringComparer.Ordinal).ToList())).RootElement.Clone();
        foreach (var listener in _wantedListeners.ToList())
        {
            listener(_wanted);
        }
    }

    private static bool WantsAllTracks(JsonElement tracks)
    {
        return tracks.ValueKind == JsonValueKind.String && tracks.GetString() == "*";
    }

    private static List<string> ListedTracks(JsonElement tracks)
    {
        if (tracks.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return tracks.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .ToList();
    }

    private static bool MatchesTrack(string track, JsonElement tracks)
    {
        if (tracks.ValueKind == JsonValueKind.String)
        {
            return tracks.GetString() == "*";
        }

        if (tracks.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tracks.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && StringComparer.Ordinal.Equals(item.GetString(), track))
                {
                    return true;
                }
            }

            // No listed tracks means the viewer takes a break without
            // unsubscribing (recording off uses this); nothing matches.
            return false;
        }

        return false;
    }

    private static bool IsCaughtUp(JsonElement envelope)
    {
        return envelope.ValueKind == JsonValueKind.Object
            && envelope.TryGetProperty("kind", out var kind)
            && kind.ValueKind == JsonValueKind.String
            && kind.GetString() == "caughtUp";
    }

    private static string TrackOf(JsonElement envelope)
    {
        if (envelope.ValueKind == JsonValueKind.Object
            && envelope.TryGetProperty("record", out var record)
            && record.ValueKind == JsonValueKind.Object
            && record.TryGetProperty("track", out var track)
            && track.ValueKind == JsonValueKind.String)
        {
            return track.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static JsonElement WrapRecord(JsonElement record)
    {
        using var document = JsonDocument.Parse($"{{\"kind\":\"record\",\"record\":{record.GetRawText()}}}");
        return document.RootElement.Clone();
    }

    private static bool TryReadRecord(JsonElement record, out string source, out string track, out string type)
    {
        source = string.Empty;
        track = string.Empty;
        type = string.Empty;
        if (record.ValueKind != JsonValueKind.Object
            || !record.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String
            || !record.TryGetProperty("source", out var sourceElement) || sourceElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        type = typeElement.GetString() ?? string.Empty;
        source = sourceElement.GetString() ?? string.Empty;
        if (type.Length == 0 || source.Length == 0)
        {
            return false;
        }

        if (record.TryGetProperty("track", out var trackElement) && trackElement.ValueKind == JsonValueKind.String)
        {
            track = trackElement.GetString() ?? string.Empty;
        }

        return true;
    }

    private static bool TryReadSpanId(JsonElement record, out string spanId)
    {
        spanId = string.Empty;
        if (record.TryGetProperty("spanId", out var spanElement) && spanElement.ValueKind == JsonValueKind.String)
        {
            spanId = spanElement.GetString() ?? string.Empty;
        }

        return spanId.Length > 0;
    }

    private static bool IsFailedSpan(JsonElement record)
    {
        if (record.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String)
        {
            return StringComparer.Ordinal.Equals(status.GetString(), "error")
                || StringComparer.Ordinal.Equals(status.GetString(), "overdue");
        }

        return false;
    }

    private static bool IsPinned(string type)
    {
        return type is "source.started" or "span.begin" or "definition" or "source.lost" or "clock.discontinuity";
    }

    private sealed class KirieDisposeAction(Action dispose) : IDisposable
    {
        public void Dispose()
        {
            dispose();
        }
    }
}

/// <summary>
/// Writes trace records as JSON Lines, one record per line.
/// Port of Electron's <c>io-trace-recording/index.ts</c>
/// (<c>IOTraceRecordingService</c>): same state model (persisted
/// <c>enabled</c> setting, runtime file path, flight-dump files), same
/// seven-day retention, same content stripping (files keep timing, counts,
/// and ids; user content stays in the live buffer only), same one-mutex
/// write ordering, same UTC file names
/// (<c>flight-&lt;reason&gt;-&lt;utc&gt;.jsonl</c>).
/// </summary>
internal sealed class KirieIoTraceRecordingService : IDisposable
{
    public const long RetentionMs = 7L * 24 * 60 * 60 * 1000;

    private readonly string _directory;
    private readonly Func<bool> _getStoredEnabled;
    private readonly Action<bool> _setStoredEnabled;
    private readonly Func<string, bool> _isSensitive;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly List<Action<KirieIoTraceRecordingStatePayload>> _listeners = [];
    private string? _filePath;
    private string? _flightFilePath;
    private string? _error;
    private bool _disposed;

    public KirieIoTraceRecordingService(
        string directory,
        Func<bool> getStoredEnabled,
        Action<bool> setStoredEnabled,
        Func<string, bool>? isSensitive = null)
    {
        _directory = directory;
        _getStoredEnabled = getStoredEnabled;
        _setStoredEnabled = setStoredEnabled;
        _isSensitive = isSensitive ?? (_ => false);
    }

    public KirieIoTraceRecordingStatePayload GetState()
    {
        return new KirieIoTraceRecordingStatePayload(_directory, _filePath is not null, _error, _filePath);
    }

    public IDisposable OnStateChange(Action<KirieIoTraceRecordingStatePayload> listener)
    {
        _listeners.Add(listener);
        return new KirieDisposeAction(() => _listeners.Remove(listener));
    }

    public async Task RestoreAsync()
    {
        if (_getStoredEnabled())
        {
            await SetEnabledAsync(true, persist: false).ConfigureAwait(false);
        }
    }

    public async Task<KirieIoTraceRecordingStatePayload> SetEnabledAsync(bool enabled, bool persist = true)
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (enabled)
            {
                StartLocked();
            }
            else
            {
                _filePath = null;
            }

            if (persist)
            {
                _setStoredEnabled(enabled);
            }

            var state = GetState();
            foreach (var listener in _listeners.ToList())
            {
                listener(state);
            }

            return state;
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task RecordAsync(JsonElement record)
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_filePath is null)
            {
                return;
            }

            await File.AppendAllTextAsync(_filePath, ForFile(record).GetRawText() + "\n").ConfigureAwait(false);
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>Writes a flight dump, also while recording is off.</summary>
    public async Task WriteFlightDumpAsync(IReadOnlyList<JsonElement> records, bool append, string reason)
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Directory.CreateDirectory(_directory);
            if (!append || _flightFilePath is null)
            {
                PruneExpiredFiles();
                _flightFilePath = Path.Combine(_directory, $"flight-{reason}-{DateTime.UtcNow:yyyy-MM-ddTHH-mm-ss-fffZ}.jsonl");
            }

            var builder = new System.Text.StringBuilder();
            foreach (var record in records)
            {
                builder.Append(ForFile(record).GetRawText());
                builder.Append('\n');
            }

            await File.AppendAllTextAsync(_flightFilePath, builder.ToString()).ConfigureAwait(false);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task DisposeAsync()
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            _filePath = null;
        }
        finally
        {
            _mutex.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _filePath = null;
        _mutex.Dispose();
    }

    private void StartLocked()
    {
        if (_filePath is not null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_directory);
            PruneExpiredFiles();
            _filePath = Path.Combine(_directory, $"{DateTime.UtcNow:yyyy-MM-ddTHH-mm-ss-fffZ}.jsonl");
            _error = null;
        }
        catch (Exception error)
        {
            _error = error.Message;
            throw;
        }
    }

    internal JsonElement ForFile(JsonElement record)
    {
        if (record.ValueKind != JsonValueKind.Object)
        {
            return record;
        }

        if (!record.TryGetProperty("attrs", out var attrs) || attrs.ValueKind != JsonValueKind.Object)
        {
            return record;
        }

        var kept = new JsonObject();
        foreach (var property in attrs.EnumerateObject())
        {
            if (IsContentAttribute(property.Name) || _isSensitive(property.Name))
            {
                continue;
            }

            kept[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        }

        var node = JsonNode.Parse(record.GetRawText())?.AsObject() ?? new JsonObject();
        node["attrs"] = kept;
        return node.Deserialize<JsonElement>();
    }

    internal static bool IsContentAttribute(string key)
    {
        return StringComparer.Ordinal.Equals(key, "content")
            || StringComparer.Ordinal.Equals(key, "secret")
            || key.EndsWith(".content", StringComparison.Ordinal)
            || key.EndsWith(".secret", StringComparison.Ordinal);
    }

    private void PruneExpiredFiles()
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        var cutoff = DateTime.UtcNow.AddMilliseconds(-RetentionMs);
        foreach (var path in Directory.GetFiles(_directory, "*.jsonl"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // One stuck file must not stop the recording.
            }
        }
    }

    private sealed class KirieDisposeAction(Action dispose) : IDisposable
    {
        public void Dispose()
        {
            dispose();
        }
    }
}

/// <summary>
/// Wires the hub, the recording service, and the io-trace Eventa channels.
/// Ports Electron's <c>io-trace-hub/register.ts</c>
/// (<c>registerIOTraceHub</c>), <c>io-trace-recording/register.ts</c>, and
/// <c>io-trace-recording/hub.ts</c> (<c>recordHubRecords</c>): records flow
/// from emit to every subscriber, recording follows the enabled state, and
/// flight dumps land in files.
/// Delta from Electron: one shared invoke context serves every window (no
/// per-window feed batching or close-source tracking); the hub still
/// accepts explicit <c>CloseSource</c> calls from the coordinator when a
/// window context goes away.
/// </summary>
internal static class KirieIoTraceWiring
{
    public static IDisposable Attach(IEventContext context, KirieIoTraceHub hub, KirieIoTraceRecordingService recording)
    {
        // Ports recordHubRecords: the subscription wants all tracks while
        // recording is on and none while it is off; the backlog before
        // caughtUp was recorded when it arrived, so only live records go to
        // files.
        var live = false;
        var hubSubscription = hub.Subscribe(
            messages =>
            {
                foreach (var message in messages)
                {
                    if (IsCaughtUpMessage(message))
                    {
                        live = true;
                        continue;
                    }

                    if (live && IsRecordMessage(message, out var record))
                    {
                        _ = recording.RecordAsync(record);
                    }
                }
            },
            recording.GetState().Enabled ? AllTracks() : NoTracks());
        var recordingState = recording.OnStateChange(state =>
        {
            live = false;
            hubSubscription.SetTracks(state.Enabled ? AllTracks() : NoTracks());
        });
        var flightDumps = hub.OnFlightDump(dump => _ = recording.WriteFlightDumpAsync(dump, append: true, reason: "error"));

        // One shared viewer for the single host context. Each subscribe call
        // replaces it and answers its own backlog; live messages fan out
        // through the feed event. Per-window batching and per-source close
        // tracking (Electron's registerIOTraceHub) are deferred: without
        // per-window contexts the coordinator reports closed sources
        // explicitly through KirieIoTraceHub.CloseSource.
        KirieIoTraceHub.KirieViewerSubscription? feedSubscription = null;
        var registrations = new List<IDisposable>
        {
            recordingState,
            flightDumps,
            new KirieDisposeAction(hubSubscription.Dispose),
            new KirieDisposeAction(() => feedSubscription?.Dispose()),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceHubEmit,
                (KirieIoTraceEmitRequestPayload payload, CancellationToken _) =>
                {
                    hub.Ingest(payload.Records);
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceHubPing,
                (EmptyPayload _, CancellationToken _) => Task.FromResult((double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceHubGet,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(hub.GetState())),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceHubSetCollecting,
                (KirieIoTraceSetCollectingRequestPayload payload, CancellationToken _) =>
                    Task.FromResult(hub.SetCollecting(payload.Collecting))),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceHubSubscribe,
                (KirieIoTraceSubscribeRequestPayload payload, CancellationToken _) =>
                {
                    var backlog = new List<JsonElement>();
                    var catchingUp = true;
                    feedSubscription?.Dispose();
                    feedSubscription = hub.Subscribe(
                        messages =>
                        {
                            if (catchingUp)
                            {
                                backlog.AddRange(messages);
                                return;
                            }

                            context.Emit(KiriePluginEvents.IoTraceHubFeed, messages);
                        },
                        payload.Tracks);
                    catchingUp = false;
                    return Task.FromResult(new KirieIoTraceSubscribeResultPayload(backlog, hub.TraceClock));
                }),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceHubSetTracks,
                (KirieIoTraceSetTracksRequestPayload payload, CancellationToken _) =>
                {
                    feedSubscription?.SetTracks(payload.Tracks);
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceHubUnsubscribe,
                (EmptyPayload _, CancellationToken _) =>
                {
                    feedSubscription?.Dispose();
                    feedSubscription = null;
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceRecordingGet,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(recording.GetState())),
            context.RegisterInvokeHandler(
                KiriePluginEvents.IoTraceRecordingSetEnabled,
                (KirieIoTraceRecordingSetEnabledRequestPayload payload, CancellationToken _) =>
                    recording.SetEnabledAsync(payload.Enabled)),
        };
        return new DisposableGroup([.. registrations]);
    }

    private static bool IsCaughtUpMessage(JsonElement message)
    {
        return message.ValueKind == JsonValueKind.Object
            && message.TryGetProperty("kind", out var kind)
            && kind.ValueKind == JsonValueKind.String
            && kind.GetString() == "caughtUp";
    }

    private static bool IsRecordMessage(JsonElement message, out JsonElement record)
    {
        record = default;
        if (message.ValueKind == JsonValueKind.Object
            && message.TryGetProperty("kind", out var kind)
            && kind.GetString() == "record"
            && message.TryGetProperty("record", out var inner))
        {
            record = inner;
            return true;
        }

        return false;
    }

    private static JsonElement AllTracks()
    {
        return JsonDocument.Parse("\"*\"").RootElement;
    }

    private static JsonElement NoTracks()
    {
        return JsonDocument.Parse("[]").RootElement;
    }

    private sealed class KirieDisposeAction(Action dispose) : IDisposable
    {
        public void Dispose()
        {
            dispose();
        }
    }
}
