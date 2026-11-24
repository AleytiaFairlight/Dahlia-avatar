using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Typed host configs over <see cref="KiriePersistedConfig{T}"/>.
///
/// Port of Electron's <c>src/main/configs/</c>:
/// <list type="bullet">
/// <item><c>global.ts</c> → <see cref="KirieGlobalAppConfig"/> (the analytics
/// switch mirror, hide-app icon, language, Spotlight shortcut, update
/// channel). Absent means on/empty, like the renderer's switches.</item>
/// <item><c>artistry.ts</c> → <see cref="KirieArtistryConfig"/> (provider plus
/// ComfyUI / Replicate / Nanobanana globals with Electron's defaults).</item>
/// <item><c>io-trace-hub.ts</c> → <see cref="KirieIOTraceHubConfig"/>
/// (<c>collecting</c>, default false).</item>
/// <item><c>io-trace-recording.ts</c> → <see cref="KirieIOTraceRecordingConfig"/>
/// (<c>enabled</c>, default false).</item>
/// </list>
/// File names match Electron exactly (<c>app-options.json</c>,
/// <c>artistry-options.json</c>, <c>io-trace-hub-options.json</c>,
/// <c>io-trace-recording-options.json</c>) with camelCase keys, so a shared
/// user-data root would read the same documents.
/// </summary>
internal sealed record KirieSpotlightAccelerator(string Key, string[] Modifiers);

internal sealed record KirieGlobalAppConfig(
    bool? ErrorReportingEnabled = null,
    bool? HideAppIcon = null,
    string? Language = null,
    KirieSpotlightAccelerator? SpotlightShortcutAccelerator = null,
    string? UpdateChannel = null);

internal sealed class KirieArtistryGlobals
{
    public string ComfyuiServerUrl { get; set; } = "http://localhost:8188";
    public List<JsonNode?> ComfyuiSavedWorkflows { get; set; } = new();
    public string ComfyuiActiveWorkflow { get; set; } = string.Empty;
    public string ReplicateApiKey { get; set; } = string.Empty;
    public string ReplicateDefaultModel { get; set; } = "black-forest-labs/flux-schnell";
    public string ReplicateAspectRatio { get; set; } = "16:9";
    public double ReplicateInferenceSteps { get; set; } = 4;
    public string NanobananaApiKey { get; set; } = string.Empty;
    public string NanobananaModel { get; set; } = "gemini-3.1-flash-image-preview";
    public string NanobananaResolution { get; set; } = "1K";
}

internal sealed class KirieArtistryConfig
{
    public string ArtistryProvider { get; set; } = "none";
    public KirieArtistryGlobals ArtistryGlobals { get; set; } = new();
}

internal sealed class KirieIOTraceHubConfig
{
    public bool Collecting { get; set; }
}

internal sealed class KirieIOTraceRecordingConfig
{
    public bool Enabled { get; set; }
}

internal static class KirieAppConfigs
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HashSet<string> ValidUpdateChannels = new(StringComparer.Ordinal)
    {
        "latest", "stable", "alpha", "beta", "nightly", "canary",
    };

    private static readonly HashSet<string> ValidModifiers = new(StringComparer.Ordinal)
    {
        "cmd-or-ctrl", "cmd", "ctrl", "alt", "shift", "super",
    };

    public static KiriePersistedConfig<KirieGlobalAppConfig> CreateGlobal(
        Func<string> userDataDir, Action<string>? onError = null)
    {
        return new KiriePersistedConfig<KirieGlobalAppConfig>(
            "app", "options.json", userDataDir,
            () => new KirieGlobalAppConfig(),
            ParseGlobal,
            value => JsonSerializer.Serialize(value, Json),
            onError);
    }

    public static KiriePersistedConfig<KirieArtistryConfig> CreateArtistry(
        Func<string> userDataDir, Action<string>? onError = null)
    {
        return new KiriePersistedConfig<KirieArtistryConfig>(
            "artistry", "options.json", userDataDir,
            () => new KirieArtistryConfig(),
            ParseArtistry,
            value => JsonSerializer.Serialize(value, Json),
            onError);
    }

    public static KiriePersistedConfig<KirieIOTraceHubConfig> CreateIOTraceHub(
        Func<string> userDataDir, Action<string>? onError = null)
    {
        return new KiriePersistedConfig<KirieIOTraceHubConfig>(
            "io-trace-hub", "options.json", userDataDir,
            () => new KirieIOTraceHubConfig(),
            ParseIOTraceHub,
            value => JsonSerializer.Serialize(value, Json),
            onError);
    }

    public static KiriePersistedConfig<KirieIOTraceRecordingConfig> CreateIOTraceRecording(
        Func<string> userDataDir, Action<string>? onError = null)
    {
        return new KiriePersistedConfig<KirieIOTraceRecordingConfig>(
            "io-trace-recording", "options.json", userDataDir,
            () => new KirieIOTraceRecordingConfig(),
            ParseIOTraceRecording,
            value => JsonSerializer.Serialize(value, Json),
            onError);
    }

    internal static (KirieGlobalAppConfig? Value, string? Issue) ParseGlobal(string raw)
    {
        KirieGlobalAppConfig? value;
        try
        {
            value = JsonSerializer.Deserialize<KirieGlobalAppConfig>(raw, Json);
        }
        catch (Exception error)
        {
            return (null, error.Message);
        }

        if (value is null)
        {
            return (null, "The global app config is empty.");
        }

        if (value.UpdateChannel is not null && !ValidUpdateChannels.Contains(value.UpdateChannel))
        {
            return (null, $"Unknown update channel: {value.UpdateChannel}.");
        }

        if (value.SpotlightShortcutAccelerator is { } accelerator)
        {
            if (string.IsNullOrEmpty(accelerator.Key))
            {
                return (null, "The Spotlight shortcut has no key.");
            }

            foreach (var modifier in accelerator.Modifiers ?? Array.Empty<string>())
            {
                if (!ValidModifiers.Contains(modifier))
                {
                    return (null, $"Unknown Spotlight shortcut modifier: {modifier}.");
                }
            }
        }

        return (value, null);
    }

    internal static (KirieArtistryConfig? Value, string? Issue) ParseArtistry(string raw)
    {
        try
        {
            var value = JsonSerializer.Deserialize<KirieArtistryConfig>(raw, Json);
            return value is null
                ? (null, "The artistry config is empty.")
                : (value, null);
        }
        catch (Exception error)
        {
            return (null, error.Message);
        }
    }

    internal static (KirieIOTraceHubConfig? Value, string? Issue) ParseIOTraceHub(string raw)
    {
        try
        {
            var value = JsonSerializer.Deserialize<KirieIOTraceHubConfig>(raw, Json);
            return value is null
                ? (null, "The IO trace hub config is empty.")
                : (value, null);
        }
        catch (Exception error)
        {
            return (null, error.Message);
        }
    }

    internal static (KirieIOTraceRecordingConfig? Value, string? Issue) ParseIOTraceRecording(string raw)
    {
        try
        {
            var value = JsonSerializer.Deserialize<KirieIOTraceRecordingConfig>(raw, Json);
            return value is null
                ? (null, "The IO trace recording config is empty.")
                : (value, null);
        }
        catch (Exception error)
        {
            return (null, error.Message);
        }
    }
}
