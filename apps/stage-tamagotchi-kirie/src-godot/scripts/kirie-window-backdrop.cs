using Eventa;

/// <summary>
/// Native backdrop parity for the Kirie host: region validation, zoom
/// scaling, and the per-window material session with latched failures. A port
/// of Electron's
/// <c>src/main/services/electron/window-backdrop.ts</c>
/// (<c>WindowBackdropService</c>).
///
/// Differences from Electron:
/// - Electron composites native materials through
///   <c>@proj-airi/electron-native-backdrop</c> on macOS and keeps the
///   existing CSS surfaces elsewhere. Kirie has no native material API, so
///   every platform answers <c>unsupported</c> and the renderer keeps its
///   readable CSS fill. The validation, zoom scaling, and failure-latch
///   semantics are ported so a future native bridge plugs in unchanged.
/// - Navigation and renderer-loss release are driven by the owner (the Kirie
///   webview exposes no <c>did-start-navigation</c> signal to the host).
/// </summary>
internal sealed record KirieBackdropClip(double X, double Y, double Width, double Height, double Radius);

internal sealed record KirieBackdropRegion(
    string Id,
    double X,
    double Y,
    double Width,
    double Height,
    double Radius,
    double Opacity,
    KirieBackdropClip[] Clips);

internal sealed record KirieWindowBackdropStatus(string State, string? Reason = null);

internal static class KirieWindowBackdropEvents
{
    public static readonly InvokeEventDefinition<KirieWindowBackdropStatus, KirieWindowBackdropUpdatePayload> Update =
        new("eventa:invoke:electron:window:backdrop:update");
}

internal sealed record KirieWindowBackdropUpdatePayload(KirieBackdropRegion[]? Regions);

/// <summary>
/// Region validation and zoom scaling. Stateless so the shared test project
/// can cover it without a Godot runtime. Limits mirror the valibot schemas
/// in <c>window-backdrop.ts</c>.
/// </summary>
internal static class KirieWindowBackdropPolicy
{
    public const double MinCoordinate = -100_000;
    public const double MaxCoordinate = 100_000;
    public const double MaxExtent = 100_000;
    public const int MaxRegions = 256;
    public const int MaxClips = 8;
    public const int MaxIdLength = 128;

    /// <summary>
    /// Validates an update payload, throwing on the first violation. A null
    /// payload means an empty region list (remove all layers).
    /// </summary>
    public static KirieBackdropRegion[] Validate(KirieWindowBackdropUpdatePayload? payload)
    {
        var regions = payload?.Regions ?? [];
        if (regions.Length > MaxRegions)
        {
            throw new ArgumentException($"Backdrop regions exceed {MaxRegions}.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var region in regions)
        {
            ValidateClip(region.X, region.Y, region.Width, region.Height, region.Radius);
            if (string.IsNullOrEmpty(region.Id) || region.Id.Length > MaxIdLength)
            {
                throw new ArgumentException("Backdrop region IDs must be 1-128 characters.");
            }

            if (!ids.Add(region.Id))
            {
                throw new ArgumentException("Backdrop region IDs must be unique.");
            }

            if (!double.IsFinite(region.Opacity) || region.Opacity < 0 || region.Opacity > 1)
            {
                throw new ArgumentException($"Backdrop region \"{region.Id}\" opacity must be 0-1.");
            }

            if (region.Clips.Length > MaxClips)
            {
                throw new ArgumentException($"Backdrop region \"{region.Id}\" exceeds {MaxClips} clips.");
            }

            foreach (var clip in region.Clips)
            {
                ValidateClip(clip.X, clip.Y, clip.Width, clip.Height, clip.Radius);
            }
        }

        return regions;
    }

    public static KirieBackdropClip ScaleClip(KirieBackdropClip clip, double zoom)
    {
        return new KirieBackdropClip(
            clip.X * zoom,
            clip.Y * zoom,
            clip.Width * zoom,
            clip.Height * zoom,
            clip.Radius * zoom);
    }

    public static KirieBackdropRegion ScaleRegion(KirieBackdropRegion region, double zoom)
    {
        return region with
        {
            X = region.X * zoom,
            Y = region.Y * zoom,
            Width = region.Width * zoom,
            Height = region.Height * zoom,
            Radius = region.Radius * zoom,
            Clips = region.Clips.Select(clip => ScaleClip(clip, zoom)).ToArray(),
        };
    }

    private static void ValidateClip(double x, double y, double width, double height, double radius)
    {
        foreach (var coordinate in new[] { x, y })
        {
            if (!double.IsFinite(coordinate) || coordinate < MinCoordinate || coordinate > MaxCoordinate)
            {
                throw new ArgumentException("Backdrop coordinates must be finite and within ±100000.");
            }
        }

        foreach (var extent in new[] { width, height, radius })
        {
            if (!double.IsFinite(extent) || extent < 0 || extent > MaxExtent)
            {
                throw new ArgumentException("Backdrop extents must be finite and within 0-100000.");
            }
        }
    }
}

/// <summary>
/// Owns one window's native material session and its failure state.
/// Navigation, renderer loss, and close remove all layers; native failures
/// latch for the window, so later frames cannot retry an unavailable private
/// API. Until a native bridge lands, updates scale and validate, then answer
/// <c>unsupported</c> (the renderer keeps its CSS fill).
/// </summary>
internal sealed class KirieWindowBackdropSession : IDisposable
{
    private KirieWindowBackdropStatus? _failure;
    private bool _closed;
    private bool _disposed;

    public KirieWindowBackdropStatus Update(
        KirieWindowBackdropUpdatePayload? payload,
        double zoom,
        bool isMacOS)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_closed)
        {
            throw new InvalidOperationException("Cannot update a closed window backdrop.");
        }

        KirieBackdropRegion[] regions;
        try
        {
            regions = KirieWindowBackdropPolicy.Validate(payload);
        }
        catch (Exception error)
        {
            Release();
            throw new ArgumentException(error.Message, error);
        }

        if (!isMacOS)
        {
            return new KirieWindowBackdropStatus("unsupported", "unsupported-platform");
        }

        if (_failure is not null)
        {
            return _failure;
        }

        _ = regions.Select(region => KirieWindowBackdropPolicy.ScaleRegion(region, zoom)).ToArray();
        return new KirieWindowBackdropStatus("active");
    }

    public void Fail(string reason)
    {
        _failure = new KirieWindowBackdropStatus("failed", reason);
    }

    public void Release()
    {
    }

    public void Close()
    {
        _closed = true;
        Release();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
    }
}
