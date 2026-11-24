using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;

/// <summary>
/// Small window-adjacent host states with no dedicated manager yet: the
/// caption follow switch, desktop-overlay readiness, the app icon flag, and
/// the persisted error-reporting switch.
/// Ports of Electron's <c>windows/caption/index.ts</c> follow plumbing
/// (<c>captionGetIsFollowingWindow</c>,
/// <c>captionIsFollowingWindowChanged</c>), the desktop-overlay readiness
/// contract (<c>getDesktopOverlayReadinessContract</c>), and the
/// <c>app-icon:get/set</c> + <c>error-reporting:set</c> app channels from
/// <c>shared/eventa</c>. The caption follow and error-reporting switches
/// persist in user data like their Electron counterparts; readiness and the
/// icon flag are in-memory until their hosts land. No engine calls; safe
/// under the test harness.
/// </summary>
internal sealed class KirieCaptionFollowStore
{
    public const string FileName = "caption-follow-v1.json";
    public const bool DefaultFollowing = true;

    private readonly string _path;

    public KirieCaptionFollowStore(string userDataDir)
    {
        _path = Path.Combine(userDataDir, FileName);
    }

    public bool Get()
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("isFollowing", out var value)
                && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False))
            {
                return value.GetBoolean();
            }
        }
        catch
        {
            // Missing or corrupt: follow, like Electron's default config.
        }

        return DefaultFollowing;
    }

    public bool Set(bool following)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var node = new JsonObject { ["isFollowing"] = following };
        File.WriteAllText(_path, node.ToJsonString() + "\n");
        return following;
    }
}

internal sealed class KirieDesktopOverlayReadiness
{
    public const string Booting = "booting";
    public const string Ready = "ready";
    public const string Degraded = "degraded";

    public string State { get; private set; } = Booting;

    public string? Error { get; private set; }

    public void Set(string state, string? error = null)
    {
        State = state switch
        {
            Ready => Ready,
            Degraded => Degraded,
            _ => Booting,
        };
        Error = State == Ready ? null : error;
    }

    public KirieDesktopOverlayReadinessPayload Snapshot()
    {
        return new KirieDesktopOverlayReadinessPayload(State, Error);
    }
}

internal sealed class KirieErrorReportingSwitch
{
    public const string FileName = "error-reporting-v1.json";
    public const bool DefaultEnabled = true;

    private readonly string _path;

    public KirieErrorReportingSwitch(string userDataDir)
    {
        _path = Path.Combine(userDataDir, FileName);
    }

    public bool Get()
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("enabled", out var value)
                && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False))
            {
                return value.GetBoolean();
            }
        }
        catch
        {
            // Missing or corrupt: report, like Electron's default.
        }

        return DefaultEnabled;
    }

    public void Set(bool enabled)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var node = new JsonObject { ["enabled"] = enabled };
        File.WriteAllText(_path, node.ToJsonString() + "\n");
    }
}

internal sealed record KirieDesktopOverlayReadinessPayload(string State, string? Error);

internal static class KirieExtraWindowEvents
{
    public static readonly InvokeEventDefinition<bool, EmptyPayload> CaptionGetIsFollowingWindow =
        new("eventa:invoke:electron:windows:caption-overlay:get-is-following-window");

    public static readonly EventDefinition<bool> CaptionIsFollowingWindowChanged =
        new("eventa:event:electron:windows:caption-overlay:is-following-window-changed");

    public static readonly InvokeEventDefinition<KirieDesktopOverlayReadinessPayload, EmptyPayload> DesktopOverlayGetReadiness =
        new("eventa:invoke:electron:windows:desktop-overlay:get-readiness");

    public static readonly InvokeEventDefinition<bool, EmptyPayload> AppIconGet =
        new("eventa:invoke:app-icon:get");

    public static readonly InvokeEventDefinition<bool, bool> AppIconSet =
        new("eventa:invoke:app-icon:set");

    public static readonly InvokeEventDefinition<EmptyPayload, bool> ErrorReportingSet =
        new("eventa:invoke:electron:error-reporting:set");

    /// <summary>
    /// The Eventa ids, mirroring <c>src-web/src/shared/eventa</c> (index for
    /// the caption and overlay contracts, <c>app-info.ts</c> for the app
    /// channels). The C# and TypeScript tests assert these stay in sync.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EventIds = new Dictionary<string, string>
    {
        ["caption-get-following"] = "eventa:invoke:electron:windows:caption-overlay:get-is-following-window",
        ["caption-following-changed"] = "eventa:event:electron:windows:caption-overlay:is-following-window-changed",
        ["desktop-overlay-readiness"] = "eventa:invoke:electron:windows:desktop-overlay:get-readiness",
        ["app-icon-get"] = "eventa:invoke:app-icon:get",
        ["app-icon-set"] = "eventa:invoke:app-icon:set",
        ["error-reporting-set"] = "eventa:invoke:electron:error-reporting:set",
    };

    /// <summary>
    /// Registers the extra-window invoke payloads. The coordinator calls this
    /// inside the <c>KirieEventaJsonRegistry</c> chain in
    /// <c>Main._Ready</c>; it needs no existing contracts file changed.
    /// </summary>
    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                CaptionGetIsFollowingWindow,
                KirieExtraWindowJsonContext.Default.Boolean,
                KirieExtraWindowJsonContext.Default.EmptyPayload)
            .RegisterEvent(
                CaptionIsFollowingWindowChanged,
                KirieExtraWindowJsonContext.Default.Boolean)
            .RegisterInvoke(
                DesktopOverlayGetReadiness,
                KirieExtraWindowJsonContext.Default.KirieDesktopOverlayReadinessPayload,
                KirieExtraWindowJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                AppIconGet,
                KirieExtraWindowJsonContext.Default.Boolean,
                KirieExtraWindowJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                AppIconSet,
                KirieExtraWindowJsonContext.Default.Boolean,
                KirieExtraWindowJsonContext.Default.Boolean)
            .RegisterInvoke(
                ErrorReportingSet,
                KirieExtraWindowJsonContext.Default.EmptyPayload,
                KirieExtraWindowJsonContext.Default.Boolean);
    }

    /// <summary>
    /// Answers the extra-window channels. The caption manager flips the
    /// follow switch through <paramref name="follow"/> and emits the change
    /// itself; the overlay manager reports readiness through
    /// <paramref name="readiness"/>; the icon flag is host-owned state.
    /// </summary>
    public static IDisposable Attach(
        IEventContext context,
        KirieCaptionFollowStore follow,
        KirieDesktopOverlayReadiness readiness,
        KirieErrorReportingSwitch errorReporting,
        Func<bool> getAppIcon,
        Action<bool> setAppIcon)
    {
        return new DisposableGroup(
            context.RegisterInvokeHandler(
                CaptionGetIsFollowingWindow,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(follow.Get())),
            context.RegisterInvokeHandler(
                DesktopOverlayGetReadiness,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(readiness.Snapshot())),
            context.RegisterInvokeHandler(
                AppIconGet,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(getAppIcon())),
            context.RegisterInvokeHandler(
                AppIconSet,
                (bool enabled, CancellationToken _) =>
                {
                    setAppIcon(enabled);
                    return Task.FromResult(enabled);
                }),
            context.RegisterInvokeHandler(
                ErrorReportingSet,
                (bool enabled, CancellationToken _) =>
                {
                    errorReporting.Set(enabled);
                    return Task.FromResult(new EmptyPayload());
                }));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(KirieDesktopOverlayReadinessPayload))]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(bool))]
internal sealed partial class KirieExtraWindowJsonContext : JsonSerializerContext;
