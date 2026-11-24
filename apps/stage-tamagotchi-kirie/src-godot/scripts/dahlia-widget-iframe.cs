using System.Text.Json;
using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;

internal sealed record WidgetIframePublishPayload(
    string? Id,
    Dictionary<string, JsonElement>? Event);
internal sealed record WidgetIframeRequestPayload(
    string Id,
    string RequestId,
    JsonElement Payload,
    double TimeoutMs);
internal sealed record WidgetIframeRequestResultPayload(
    string? Id,
    string? RequestId,
    bool? Ok,
    JsonElement? Result,
    string? Error);

/// <summary>
/// A validated renderer-to-main iframe request result.
/// </summary>
internal abstract record WidgetIframeRequestResult(string Id, string RequestId);
internal sealed record WidgetIframeRequestSuccess(
    string Id,
    string RequestId,
    Dictionary<string, JsonElement> Result) : WidgetIframeRequestResult(Id, RequestId);
internal sealed record WidgetIframeRequestFailure(
    string Id,
    string RequestId,
    string Error) : WidgetIframeRequestResult(Id, RequestId);

/// <summary>
/// Widget iframe relay and renderer-surface contracts.
/// Mirrors the widgets entries in the Electron shared eventa module:
/// widgetsIframePublish, widgetsIframeRequestEvent, widgetsIframeRequestResultEvent,
/// widgetsUpdateEvent, widgetsRemoveEvent, and widgetsClearEvent.
/// WidgetContracts.cs is frozen, so these live here instead of beside it.
/// </summary>
internal static class WidgetIframeContracts
{
    public static readonly InvokeEventDefinition<EmptyPayload, WidgetIframePublishPayload> IframePublish =
        new("eventa:invoke:electron:windows:widgets:iframe-publish");
    public static readonly EventDefinition<WidgetIframeRequestPayload> IframeRequest =
        new("eventa:event:electron:windows:widgets:iframe-request");
    public static readonly EventDefinition<WidgetIframeRequestResultPayload> IframeRequestResult =
        new("eventa:event:electron:windows:widgets:iframe-request-result");
    public static readonly EventDefinition<WidgetMutationPayload> RenderUpdate =
        new("eventa:event:electron:windows:widgets:update");
    public static readonly EventDefinition<WidgetIdPayload> RenderRemove =
        new("eventa:event:electron:windows:widgets:remove");
    public static readonly EventDefinition<EmptyPayload> RenderClear =
        new("eventa:event:electron:windows:widgets:clear");

    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                IframePublish,
                AiriDesktopJsonContext.Default.EmptyPayload,
                WidgetIframeJsonContext.Default.WidgetIframePublishPayload)
            .RegisterEvent(IframeRequest, WidgetIframeJsonContext.Default.WidgetIframeRequestPayload)
            .RegisterEvent(IframeRequestResult, WidgetIframeJsonContext.Default.WidgetIframeRequestResultPayload)
            .RegisterEvent(RenderUpdate, WidgetJsonContext.Default.WidgetMutationPayload)
            .RegisterEvent(RenderRemove, WidgetJsonContext.Default.WidgetIdPayload)
            .RegisterEvent(RenderClear, AiriDesktopJsonContext.Default.EmptyPayload);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WidgetIframePublishPayload))]
[JsonSerializable(typeof(WidgetIframeRequestPayload))]
[JsonSerializable(typeof(WidgetIframeRequestResultPayload))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class WidgetIframeJsonContext : JsonSerializerContext;

/// <summary>
/// Coordinates pending main-to-widget-iframe requests.
/// The widget renderer is an asynchronous relay between the host and the mounted
/// iframe, so this helper owns the correlation, timeout, widget-id isolation, and
/// close cleanup policy. Mirrors iframe-request-coordinator.ts in the Electron host.
/// Engine-free; timeouts use a plain timer so tests can drive them.
/// </summary>
internal sealed class WidgetIframeRequestCoordinator : IDisposable
{
    public const double DefaultTimeoutMs = 30000;
    public const string ClosedMessage = "Gamelet was closed before the request completed.";

    private readonly Lock _gate = new();
    private readonly Func<string, bool> _hasWidget;
    private readonly Func<string, bool> _hasRelay;
    private readonly Action<WidgetIframeRequestPayload> _emitRequest;
    private readonly Dictionary<string, PendingRequest> _pending = new(StringComparer.Ordinal);
    private bool _disposed;

    public WidgetIframeRequestCoordinator(
        Func<string, bool> hasWidget,
        Func<string, bool> hasRelay,
        Action<WidgetIframeRequestPayload> emitRequest)
    {
        _hasWidget = hasWidget;
        _hasRelay = hasRelay;
        _emitRequest = emitRequest;
    }

    /// <summary>
    /// Sends a correlated request to a mounted widget iframe through its renderer.
    /// </summary>
    public Task<Dictionary<string, JsonElement>> RequestWidgetIframeAsync(
        string id,
        Dictionary<string, JsonElement> payload,
        double? timeoutMs = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_hasWidget(id))
        {
            throw new ArgumentException($"Gamelet `{id}` is not open.", nameof(id));
        }

        if (!_hasRelay(id))
        {
            throw new InvalidOperationException("Gamelet iframe relay is not available.");
        }

        var requestId = Guid.NewGuid().ToString("N");
        var timeout = timeoutMs ?? DefaultTimeoutMs;
        var completion = new TaskCompletionSource<Dictionary<string, JsonElement>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new Timer(
            _ => Timeout(requestId, timeout),
            null,
            TimeSpan.FromMilliseconds(timeout),
            System.Threading.Timeout.InfiniteTimeSpan);

        lock (_gate)
        {
            _pending[requestId] = new PendingRequest(id, requestId, completion, timer);
        }

        _emitRequest(new WidgetIframeRequestPayload(
            id,
            requestId,
            JsonSerializer.SerializeToElement(payload),
            timeout));
        return completion.Task;
    }

    /// <summary>
    /// Settles the pending request that matches a renderer-to-main iframe result.
    /// Unknown or mismatched results are ignored, as in the Electron coordinator.
    /// </summary>
    public void PublishResult(WidgetIframeRequestResult result)
    {
        PendingRequest? pending;
        lock (_gate)
        {
            if (!_pending.TryGetValue(result.RequestId, out pending) || pending.Id != result.Id)
            {
                return;
            }

            _pending.Remove(result.RequestId);
        }

        pending.Timer.Dispose();
        if (result is WidgetIframeRequestSuccess success)
        {
            pending.Completion.TrySetResult(success.Result);
        }
        else if (result is WidgetIframeRequestFailure failure)
        {
            pending.Completion.TrySetException(new InvalidOperationException(failure.Error));
        }
    }

    /// <summary>
    /// Rejects the pending requests of one closed widget.
    /// </summary>
    public void RejectPending(string id, string? message = null)
    {
        RejectWhere(
            pending => StringComparer.Ordinal.Equals(pending.Id, id),
            message ?? ClosedMessage);
    }

    /// <summary>
    /// Rejects every pending request, used on host shutdown.
    /// </summary>
    public void RejectAll(string? message = null)
    {
        RejectWhere(_ => true, message ?? ClosedMessage);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        RejectAll();
    }

    private void Timeout(string requestId, double timeout)
    {
        PendingRequest? pending;
        lock (_gate)
        {
            if (!_pending.Remove(requestId, out pending))
            {
                return;
            }
        }

        pending.Timer.Dispose();
        pending.Completion.TrySetException(
            new TimeoutException($"Gamelet request timed out after {timeout}ms."));
    }

    private void RejectWhere(Func<PendingRequest, bool> match, string message)
    {
        List<PendingRequest> rejected = [];
        lock (_gate)
        {
            foreach (var pair in _pending)
            {
                if (match(pair.Value))
                {
                    rejected.Add(pair.Value);
                }
            }

            foreach (var pending in rejected)
            {
                _pending.Remove(pending.RequestId);
            }
        }

        foreach (var pending in rejected)
        {
            pending.Timer.Dispose();
            pending.Completion.TrySetException(new InvalidOperationException(message));
        }
    }

    private sealed record PendingRequest(
        string Id,
        string RequestId,
        TaskCompletionSource<Dictionary<string, JsonElement>> Completion,
        Timer Timer);
}
