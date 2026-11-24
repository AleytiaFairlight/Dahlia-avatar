using System.Text.Json;

/// <summary>
/// Validates widget payloads at the invoke boundary before they reach
/// <see cref="WidgetWindowManager"/>.
/// Mirrors apps/stage-tamagotchi/src/main/services/airi/widgets/validation.ts.
/// Engine-free so the shared test harness can exercise every rule.
/// </summary>
internal static class DahliaWidgetValidation
{
    /// <summary>
    /// Trims a widget id. Empty or whitespace-only input reads as no id.
    /// </summary>
    public static string? NormalizeWidgetId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var normalized = id.Trim();
        return normalized.Length == 0 ? null : normalized;
    }

    /// <summary>
    /// Trims a widget id for open/prepare flows. Empty input reads as no id.
    /// </summary>
    public static string? NormalizeOptionalWidgetId(string? id)
    {
        return NormalizeWidgetId(id);
    }

    /// <summary>
    /// Trims a widget id for destructive flows. Empty input throws with the given reason.
    /// </summary>
    public static string NormalizeRequiredWidgetId(string? id, string reason = "id is required.")
    {
        return NormalizeWidgetId(id) ?? throw new ArgumentException(reason, nameof(id));
    }

    /// <summary>
    /// Normalizes an add-flow expiry. Missing reads as zero (live until an explicit close).
    /// </summary>
    public static double NormalizeAddTtlMs(double? ttlMs)
    {
        return NormalizeTtlMs(ttlMs) ?? 0;
    }

    /// <summary>
    /// Normalizes an update-flow expiry. Missing keeps the current expiry time.
    /// </summary>
    public static double? NormalizeUpdateTtlMs(double? ttlMs)
    {
        return NormalizeTtlMs(ttlMs);
    }

    private static double? NormalizeTtlMs(double? ttlMs)
    {
        if (ttlMs is null)
        {
            return null;
        }

        var value = ttlMs.Value;
        if (!double.IsFinite(value) || value < 0)
        {
            throw new ArgumentException("ttlMs must be a non-negative finite number.", nameof(ttlMs));
        }

        return Math.Floor(value);
    }

    /// <summary>
    /// Floors a widget window size and drops invalid constraints.
    /// Returns null when the width or height is missing or not positive,
    /// mirroring normalizeWidgetWindowSize in the Electron host.
    /// </summary>
    public static WidgetWindowSizePayload? NormalizeWidgetWindowSize(WidgetWindowSizePayload? size)
    {
        if (size is null || size.Width is not { } width || size.Height is not { } height)
        {
            return null;
        }

        if (width <= 0 || height <= 0)
        {
            return null;
        }

        return new WidgetWindowSizePayload(
            width,
            height,
            NormalizeConstraint(size.MinWidth),
            NormalizeConstraint(size.MinHeight),
            NormalizeConstraint(size.MaxWidth),
            NormalizeConstraint(size.MaxHeight));
    }

    private static int? NormalizeConstraint(int? value)
    {
        return value is > 0 ? value : null;
    }

    /// <summary>
    /// Validates and normalizes a widget spawn payload at the invoke boundary.
    /// </summary>
    public static WidgetMutationPayload ValidateAdd(WidgetMutationPayload? payload)
    {
        if (payload is null)
        {
            throw new ArgumentException("widgets.add requires a payload.");
        }

        var componentName = payload.ComponentName?.Trim();
        if (string.IsNullOrEmpty(componentName))
        {
            throw new ArgumentException("componentName is required to spawn a widget.");
        }

        WidgetWindowSizePayload? windowSize = null;
        if (payload.WindowSize is not null)
        {
            windowSize = NormalizeWidgetWindowSize(payload.WindowSize)
                ?? throw new ArgumentException("windowSize must contain a positive finite width and height.");
        }

        return payload with
        {
            Id = NormalizeWidgetId(payload.Id),
            ComponentName = componentName,
            ComponentProps = payload.ComponentProps ?? [],
            TtlMs = NormalizeAddTtlMs(payload.TtlMs),
            WindowSize = windowSize,
        };
    }

    /// <summary>
    /// Validates and normalizes a widget update payload at the invoke boundary.
    /// </summary>
    public static WidgetMutationPayload ValidateUpdate(WidgetMutationPayload? payload)
    {
        if (payload is null)
        {
            throw new ArgumentException("widgets.update requires a payload.");
        }

        var id = NormalizeWidgetId(payload.Id)
            ?? throw new ArgumentException("id is required to update a widget.");

        WidgetWindowSizePayload? windowSize = payload.WindowSize;
        if (payload.WindowSize is not null)
        {
            windowSize = NormalizeWidgetWindowSize(payload.WindowSize)
                ?? throw new ArgumentException("windowSize must contain a positive finite width and height.");
        }

        return payload with
        {
            Id = id,
            TtlMs = NormalizeUpdateTtlMs(payload.TtlMs),
            WindowSize = windowSize,
        };
    }

    /// <summary>
    /// Validates an iframe-published widget event at the invoke boundary.
    /// </summary>
    public static Dictionary<string, JsonElement> ValidateWidgetIframeEvent(
        Dictionary<string, JsonElement>? evt)
    {
        if (evt is null)
        {
            throw new ArgumentException("iframe event must be a plain object.");
        }

        return evt;
    }

    /// <summary>
    /// Validates a renderer-to-main iframe request result before it settles
    /// a pending gamelet request.
    /// </summary>
    public static WidgetIframeRequestResult ValidateWidgetIframeRequestResult(
        WidgetIframeRequestResultPayload? result)
    {
        if (result is null)
        {
            throw new ArgumentException("iframe request result must be a plain object.");
        }

        var id = NormalizeWidgetId(result.Id)
            ?? throw new ArgumentException("iframe request result id is required.");
        var requestId = NormalizeWidgetId(result.RequestId)
            ?? throw new ArgumentException("iframe request result requestId is required.");

        if (result.Ok == true)
        {
            if (result.Result is not { } okResult || okResult.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("iframe request result payload must be a plain object.");
            }

            var response = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in okResult.EnumerateObject())
            {
                response[property.Name] = property.Value;
            }

            return new WidgetIframeRequestSuccess(id, requestId, response);
        }

        if (result.Ok == false)
        {
            if (string.IsNullOrWhiteSpace(result.Error))
            {
                throw new ArgumentException("iframe request result error is required.");
            }

            return new WidgetIframeRequestFailure(id, requestId, result.Error);
        }

        throw new ArgumentException("iframe request result ok must be a boolean.");
    }
}
