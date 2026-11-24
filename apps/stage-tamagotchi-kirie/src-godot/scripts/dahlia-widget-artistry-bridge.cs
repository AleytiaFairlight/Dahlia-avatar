using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eventa;
using Godot;
using NetHttpClient = System.Net.Http.HttpClient;

/// <summary>
/// Persisted artistry provider choice and provider globals.
/// Mirrors the artistry config in apps/stage-tamagotchi/src/main/configs/artistry.ts
/// (section artistry, file options.json). Engine-free: the directory is injected
/// so tests can point at a temp folder.
/// </summary>
internal sealed record ArtistryConfigData(
    string Provider,
    Dictionary<string, JsonElement> Globals);

internal sealed class ArtistryConfigStore
{
    public const string FileName = "artistry-options.json";
    public const string DefaultProvider = "none";
    public const string DefaultServerUrl = "http://localhost:8188";

    private readonly string _path;

    public ArtistryConfigStore(string directory)
    {
        _path = Path.Combine(directory, FileName);
        Current = Load();
    }

    public ArtistryConfigData Current { get; private set; }

    public void Update(string? provider, Dictionary<string, JsonElement>? globals)
    {
        Current = new ArtistryConfigData(
            string.IsNullOrWhiteSpace(provider) ? Current.Provider : provider.Trim().ToLowerInvariant(),
            globals ?? Current.Globals);
        Save();
    }

    private ArtistryConfigData Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_path));
                var root = doc.RootElement;
                var provider = root.TryGetProperty("artistryProvider", out var providerElement)
                    && providerElement.ValueKind == JsonValueKind.String
                    ? providerElement.GetString() ?? DefaultProvider
                    : DefaultProvider;
                var globals = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                if (root.TryGetProperty("artistryGlobals", out var globalsElement)
                    && globalsElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in globalsElement.EnumerateObject())
                    {
                        globals[property.Name] = property.Value.Clone();
                    }
                }
                else
                {
                    globals = DefaultGlobals();
                }

                return new ArtistryConfigData(provider.Trim().ToLowerInvariant(), globals);
            }
        }
        catch (Exception)
        {
            // A corrupt options file falls back to defaults, like the Electron autoHeal config.
        }

        return new ArtistryConfigData(DefaultProvider, DefaultGlobals());
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
            File.WriteAllText(_path, JsonSerializer.Serialize(new
            {
                artistryProvider = Current.Provider,
                artistryGlobals = Current.Globals,
            }));
        }
        catch (Exception error)
        {
            GD.Print($"[artistry] Could not save the artistry config: {error.Message}.");
        }
    }

    internal static Dictionary<string, JsonElement> DefaultGlobals()
    {
        return new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["comfyuiServerUrl"] = JsonSerializer.SerializeToElement(DefaultServerUrl),
            ["comfyuiSavedWorkflows"] = JsonSerializer.SerializeToElement(Array.Empty<object>()),
            ["comfyuiActiveWorkflow"] = JsonSerializer.SerializeToElement(string.Empty),
            ["replicateApiKey"] = JsonSerializer.SerializeToElement(string.Empty),
            ["replicateDefaultModel"] = JsonSerializer.SerializeToElement("black-forest-labs/flux-schnell"),
            ["replicateAspectRatio"] = JsonSerializer.SerializeToElement("16:9"),
            ["replicateInferenceSteps"] = JsonSerializer.SerializeToElement(4),
            ["nanobananaApiKey"] = JsonSerializer.SerializeToElement(string.Empty),
            ["nanobananaModel"] = JsonSerializer.SerializeToElement("gemini-3.1-flash-image-preview"),
            ["nanobananaResolution"] = JsonSerializer.SerializeToElement("1K"),
        };
    }
}

/// <summary>
/// Volatile per-character artistry defaults synced from the renderer.
/// Mirrors the cardDefaults snapshot in artistry-bridge.ts.
/// </summary>
internal sealed record ArtistryCardDefaults(
    string? Provider,
    string? Model,
    string? PromptPrefix,
    Dictionary<string, JsonElement>? Options,
    Dictionary<string, JsonElement>? Globals);

/// <summary>
/// Engine-free artistry helpers: fingerprinting, placeholder substitution,
/// workflow override application, and provider input builders.
/// Mirrors the pure parts of artistry-bridge.ts and providers/*.ts.
/// </summary>
internal static class ArtistryBridge
{
    private static readonly string[] ReservedExtraKeys = ["template", "internalJobId", "remixId", "options"];

    public static string? ExtraString(Dictionary<string, JsonElement>? extra, string key)
    {
        if (extra is not null
            && extra.TryGetValue(key, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    public static string? ExtraPath(Dictionary<string, JsonElement>? extra, string key, string nested)
    {
        if (extra is not null
            && extra.TryGetValue(key, out var value)
            && value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty(nested, out var inner)
            && inner.ValueKind == JsonValueKind.String)
        {
            return inner.GetString();
        }

        return null;
    }

    public static string? GlobalsString(Dictionary<string, JsonElement>? globals, string key)
    {
        return ExtraString(globals, key);
    }

    public static double? GlobalsNumber(Dictionary<string, JsonElement>? globals, string key)
    {
        if (globals is not null
            && globals.TryGetValue(key, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number))
        {
            return number;
        }

        return null;
    }

    /// <summary>
    /// Builds the deduplication fingerprint for a headless request.
    /// The source image is hashed separately so the fingerprint stays small.
    /// </summary>
    public static string BuildHeadlessFingerprint(
        string prompt, string? model, string? provider, string optionsJson,
        string sourceImage, string globalsJson)
    {
        var imageHash = string.IsNullOrEmpty(sourceImage)
            ? "NONE"
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceImage)));
        var globalsHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(globalsJson)));
        var fingerprint = JsonSerializer.Serialize(new
        {
            p = prompt,
            m = model,
            pr = provider,
            o = optionsJson,
            ih = imageHash,
            gh = globalsHash,
        });
        return fingerprint;
    }

    /// <summary>
    /// Parses a JSON-like value into an object record. Strings are JSON-parsed,
    /// objects pass through, anything else reads as empty. Mirrors robustParse.
    /// </summary>
    public static Dictionary<string, JsonElement> RobustParse(JsonElement? value)
    {
        if (value is not { } element)
        {
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            var record = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                record[property.Name] = property.Value.Clone();
            }

            return record;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        var record = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                        foreach (var property in doc.RootElement.EnumerateObject())
                        {
                            record[property.Name] = property.Value.Clone();
                        }

                        return record;
                    }
                }
                catch (JsonException)
                {
                    // Malformed JSON reads as empty, as in the Electron bridge.
                }
            }
        }

        return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Recursively replaces {{PLACEHOLDER}} tokens in a JSON tree.
    /// </summary>
    public static JsonNode? ReplacePlaceholders(JsonNode? node, Dictionary<string, string> replacements)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            foreach (var pair in replacements)
            {
                text = text.Replace(pair.Key, pair.Value, StringComparison.Ordinal);
            }

            return JsonValue.Create(text);
        }

        if (node is JsonObject obj)
        {
            var replacement = new JsonObject();
            foreach (var pair in obj)
            {
                replacement[pair.Key] = ReplacePlaceholders(pair.Value, replacements);
            }

            return replacement;
        }

        if (node is JsonArray array)
        {
            var replacement = new JsonArray();
            foreach (var item in array)
            {
                replacement.Add(ReplacePlaceholders(item, replacements));
            }

            return replacement;
        }

        return node?.DeepClone();
    }

    /// <summary>
    /// Applies request overrides to a ComfyUI workflow template.
    /// Mirrors ComfyUIProvider.applyOverrides in the Electron host.
    /// </summary>
    public static JsonNode? ApplyWorkflowOverrides(
        JsonElement workflow, JsonElement exposedFields, ArtistryRequest request)
    {
        var prompt = JsonNode.Parse(
            workflow.ValueKind == JsonValueKind.Undefined ? "{}" : workflow.GetRawText());
        var overrides = new Dictionary<string, Dictionary<string, JsonNode?>>(StringComparer.Ordinal);
        Dictionary<string, JsonNode?> ForNode(string title)
        {
            if (!overrides.TryGetValue(title, out var node))
            {
                node = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                overrides[title] = node;
            }

            return node;
        }

        var exposed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (exposedFields.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in exposedFields.EnumerateObject())
            {
                var allowed = new HashSet<string>(StringComparer.Ordinal);
                if (field.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in field.Value.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } name)
                        {
                            allowed.Add(name);
                        }
                    }
                }

                exposed[field.Name] = allowed;
            }
        }

        var extraJson = JsonSerializer.Serialize(request.Extra ?? new Dictionary<string, JsonElement>());
        var hasPromptPlaceholder = extraJson.Contains("{{PROMPT}}", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(request.Prompt) && !hasPromptPlaceholder)
        {
            foreach (var pair in exposed)
            {
                if (pair.Value.Contains("text"))
                {
                    ForNode(pair.Key)["text"] = JsonValue.Create(request.Prompt);
                    break;
                }
            }
        }

        if (request.Extra is not null)
        {
            foreach (var pair in request.Extra)
            {
                if (ReservedExtraKeys.Contains(pair.Key, StringComparer.Ordinal))
                {
                    continue;
                }

                if (pair.Value.ValueKind == JsonValueKind.Object)
                {
                    var node = ForNode(pair.Key);
                    foreach (var field in pair.Value.EnumerateObject())
                    {
                        node[field.Name] = JsonNode.Parse(field.Value.GetRawText());
                    }
                }
            }
        }

        if (request.Extra is not null
            && request.Extra.TryGetValue("options", out var options)
            && options.ValueKind == JsonValueKind.Object)
        {
            foreach (var nodeOverride in options.EnumerateObject())
            {
                if (nodeOverride.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var node = ForNode(nodeOverride.Name);
                foreach (var field in nodeOverride.Value.EnumerateObject())
                {
                    node[field.Name] = JsonNode.Parse(field.Value.GetRawText());
                }
            }
        }

        if (prompt is JsonObject promptObject)
        {
            foreach (var nodePair in promptObject)
            {
                if (nodePair.Value is not JsonObject node)
                {
                    continue;
                }

                var title = node["_meta"]?["title"]?.GetValue<string>();
                if (title is null || !overrides.TryGetValue(title, out var nodeOverrides))
                {
                    continue;
                }

                if (!node.TryGetPropertyValue("inputs", out var inputs) || inputs is not JsonObject inputsObject)
                {
                    continue;
                }

                foreach (var field in nodeOverrides)
                {
                    if (exposed.TryGetValue(title, out var allowed) && allowed.Contains(field.Key))
                    {
                        inputsObject[field.Key] = field.Value?.DeepClone();
                    }
                }
            }

            // Auto-randomize an exposed seed that the caller did not set.
            var random = new Random();
            foreach (var pair in exposed)
            {
                if (!pair.Value.Contains("seed"))
                {
                    continue;
                }

                if (overrides.TryGetValue(pair.Key, out var nodeOverrides)
                    && nodeOverrides.ContainsKey("seed"))
                {
                    continue;
                }

                foreach (var nodePair in promptObject)
                {
                    if (nodePair.Value is JsonObject node
                        && node["_meta"]?["title"]?.GetValue<string>() == pair.Key
                        && node["inputs"] is JsonObject inputsObject)
                    {
                        inputsObject["seed"] = JsonValue.Create(random.Next());
                        break;
                    }
                }
            }
        }

        return prompt;
    }

    /// <summary>
    /// Finds the first output image URL in a ComfyUI /history entry.
    /// </summary>
    public static string? FindHistoryImage(JsonElement entry, string serverUrl)
    {
        if (entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("outputs", out var outputs)
            || outputs.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var node in outputs.EnumerateObject())
        {
            if (node.Value.ValueKind != JsonValueKind.Object
                || !node.Value.TryGetProperty("images", out var images)
                || images.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var image in images.EnumerateArray())
            {
                if (image.ValueKind != JsonValueKind.Object
                    || !image.TryGetProperty("filename", out var filename)
                    || filename.GetString() is not { } name)
                {
                    continue;
                }

                var subfolder = image.TryGetProperty("subfolder", out var subfolderElement)
                    ? subfolderElement.GetString() ?? string.Empty
                    : string.Empty;
                var type = image.TryGetProperty("type", out var typeElement)
                    ? typeElement.GetString() ?? "output"
                    : "output";
                return $"{serverUrl}/view?filename={Uri.EscapeDataString(name)}"
                    + $"&subfolder={Uri.EscapeDataString(subfolder)}"
                    + $"&type={Uri.EscapeDataString(type)}";
            }
        }

        return null;
    }

    /// <summary>
    /// Builds the Replicate input record: defaults, safe overrides, and
    /// {{IMAGE}}/{{PROMPT}} placeholder resolution. Mirrors replicate.ts.
    /// </summary>
    public static JsonObject BuildReplicateInput(
        ArtistryRequest request, string aspectRatio, int inferenceSteps)
    {
        var input = new JsonObject
        {
            ["go_fast"] = true,
            ["aspect_ratio"] = aspectRatio,
            ["output_format"] = "png",
            ["output_quality"] = 80,
            ["num_inference_steps"] = inferenceSteps,
        };
        var extraText = JsonSerializer.Serialize(request.Extra ?? new Dictionary<string, JsonElement>());
        var hasPromptPlaceholder = extraText.Contains("{{PROMPT}}", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(request.Prompt) && !hasPromptPlaceholder)
        {
            input["prompt"] = TruncatePrompt(request.Prompt, 380);
        }

        if (request.Extra is not null)
        {
            foreach (var pair in request.Extra)
            {
                if (pair.Key is "image" or "internalJobId" or "remixId")
                {
                    continue;
                }

                if (pair.Key == "prompt")
                {
                    continue;
                }

                input[pair.Key] = JsonNode.Parse(pair.Value.GetRawText());
            }
        }

        var base64Image = ExtraString(request.Extra, "image") ?? string.Empty;
        var dataUrl = base64Image.StartsWith("data:", StringComparison.Ordinal)
            ? base64Image
            : $"data:image/jpeg;base64,{base64Image}";
        var truncatedPrompt = TruncatePrompt(request.Prompt ?? string.Empty, 380);
        ReplaceReplicatePlaceholders(input, dataUrl, truncatedPrompt);
        if (input["prompt"] is JsonValue promptValue
            && promptValue.TryGetValue<string>(out var promptText)
            && !hasPromptPlaceholder)
        {
            input["prompt"] = TruncatePrompt(promptText, 380);
        }

        return input;
    }

    private static void ReplaceReplicatePlaceholders(JsonNode node, string dataUrl, string prompt)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj.ToList())
            {
                if (pair.Value is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    text = text.Replace("{{IMAGE}}", dataUrl, StringComparison.Ordinal);
                    text = text.Replace("{{PROMPT}}", prompt, StringComparison.Ordinal);
                    obj[pair.Key] = text;
                }
                else if (pair.Value is not null)
                {
                    ReplaceReplicatePlaceholders(pair.Value, dataUrl, prompt);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                if (array[index] is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    text = text.Replace("{{IMAGE}}", dataUrl, StringComparison.Ordinal);
                    text = text.Replace("{{PROMPT}}", prompt, StringComparison.Ordinal);
                    array[index] = text;
                }
                else if (array[index] is not null)
                {
                    ReplaceReplicatePlaceholders(array[index]!, dataUrl, prompt);
                }
            }
        }
    }

    public static string TruncatePrompt(string prompt, int maxChars = 380)
    {
        if (prompt.Length <= maxChars)
        {
            return prompt;
        }

        return prompt[..maxChars] + "...";
    }

    /// <summary>
    /// Extracts the first image URL from a Replicate prediction payload.
    /// </summary>
    public static string? FindReplicateImage(JsonElement root)
    {
        if (!root.TryGetProperty("output", out var output))
        {
            return null;
        }

        var items = output.ValueKind == JsonValueKind.Array
            ? output.EnumerateArray().ToList()
            : new List<JsonElement> { output };
        foreach (var item in items)
        {
            string? candidate = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Object when item.TryGetProperty("url", out var url)
                    && url.ValueKind == JsonValueKind.String => url.GetString(),
                _ => null,
            };
            if (!string.IsNullOrEmpty(candidate)
                && (candidate.StartsWith("http", StringComparison.Ordinal)
                    || candidate.StartsWith("data:", StringComparison.Ordinal)))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Extracts the first inline image data URL from a Gemini generateContent payload.
    /// </summary>
    public static string? FindGeminiImage(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var candidate in candidates.EnumerateArray())
        {
            if (!candidate.TryGetProperty("content", out var content)
                || !content.TryGetProperty("parts", out var parts)
                || parts.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object
                    && part.TryGetProperty("inlineData", out var inlineData)
                    && inlineData.TryGetProperty("data", out var data)
                    && data.GetString() is { } base64
                    && !string.IsNullOrEmpty(base64))
                {
                    var mime = inlineData.TryGetProperty("mimeType", out var mimeElement)
                        ? mimeElement.GetString() ?? "image/png"
                        : "image/png";
                    return $"data:{mime};base64,{base64}";
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Routes widget spawn/update triggers to artistry providers and answers headless
/// generation invokes. Mirrors setupArtistryBridge in artistry-bridge.ts.
/// </summary>
internal sealed class ArtistryBridgeService : IDisposable
{
    private const int HeadlessTimeoutMs = 1000 * 60 * 5;

    private readonly WidgetWindowManager _widgets;
    private readonly ArtistryConfigStore _config;
    private readonly NetHttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly Dictionary<string, IArtistryProvider> _providers;
    private readonly Dictionary<string, Task<ArtistryHeadlessResultPayload>> _pendingHeadless = new();
    private readonly Dictionary<string, string> _lastTrigger = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _activeRuns = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private ArtistryCardDefaults _cardDefaults = new(null, null, null, null, null);
    private bool _disposed;

    public ArtistryBridgeService(WidgetWindowManager widgets, string configDirectory)
    {
        _widgets = widgets;
        _config = new ArtistryConfigStore(configDirectory);
        _providers = new Dictionary<string, IArtistryProvider>(StringComparer.OrdinalIgnoreCase)
        {
            ["comfyui"] = new ComfyUIArtistryProvider(_http),
            ["replicate"] = new ReplicateArtistryProvider(_http),
            ["nanobanana"] = new NanoBananaArtistryProvider(_http),
        };
        widgets.PushCoercer = CoercePushTtl;
        widgets.Pushed += OnWidgetChanged;
        widgets.Updated += OnWidgetChanged;
    }

    public IDisposable Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var headless = context.RegisterInvokeHandler(
            ArtistryContracts.GenerateHeadless,
            async (ArtistryHeadlessRequestPayload payload, CancellationToken cancellationToken) =>
                await GenerateHeadlessAsync(payload, cancellationToken));
        var sync = context.RegisterInvokeHandler(
            ArtistryContracts.SyncConfig,
            (ArtistrySyncPayload payload, CancellationToken _) =>
            {
                SyncConfig(payload);
                return Task.FromResult(new EmptyPayload());
            });
        var test = context.RegisterInvokeHandler(
            ArtistryContracts.TestComfyUIConnection,
            async (ArtistryTestRequestPayload payload, CancellationToken cancellationToken) =>
                await TestComfyConnectionAsync(payload.Url, cancellationToken));
        return new Binding(headless, sync, test, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _widgets.PushCoercer = null;
        _widgets.Pushed -= OnWidgetChanged;
        _widgets.Updated -= OnWidgetChanged;
        _http.Dispose();
    }

    /// <summary>
    /// Living-wall widgets never expire on their own. Mirrors the pushWidget
    /// interceptor that forces infinite TTL for comfy/artistry components.
    /// </summary>
    internal static WidgetMutationPayload CoercePushTtl(WidgetMutationPayload payload)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(payload.ComponentName?.Trim(), "comfy")
            || StringComparer.OrdinalIgnoreCase.Equals(payload.ComponentName?.Trim(), "artistry"))
        {
            return payload with { TtlMs = 0 };
        }

        return payload;
    }

    internal void SyncConfig(ArtistrySyncPayload payload)
    {
        GD.Print($"[artistry] Syncing artistry config to host. Provider: {payload.Provider}.");
        var globals = ArtistryBridge.RobustParse(payload.Globals);
        _config.Update(payload.Provider, globals.Count == 0 ? null : globals);
        _cardDefaults = new ArtistryCardDefaults(
            payload.Provider,
            payload.Model,
            payload.PromptPrefix,
            ArtistryBridge.RobustParse(payload.Options),
            globals);
    }

    internal async Task<ArtistryConnectionResultPayload> TestComfyConnectionAsync(
        string url, CancellationToken cancellationToken)
    {
        GD.Print($"[artistry] Testing ComfyUI connection at: {url}.");
        try
        {
            var normalized = url.TrimEnd('/');
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using var response = await _http.GetAsync($"{normalized}/system_stats", linked.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(linked.Token));
            var gpus = new List<string>();
            double? vram = null;
            if (doc.RootElement.TryGetProperty("devices", out var devices)
                && devices.ValueKind == JsonValueKind.Array)
            {
                foreach (var device in devices.EnumerateArray())
                {
                    if (device.TryGetProperty("name", out var name)
                        && name.GetString() is { } gpu)
                    {
                        gpus.Add(gpu);
                    }

                    vram ??= device.TryGetProperty("vram_total", out var memory)
                        && memory.TryGetDouble(out var byteCount)
                        ? byteCount
                        : null;
                }
            }

            var vramText = vram is { } bytes
                ? $" ({bytes / 1024 / 1024 / 1024:F1} GB VRAM)"
                : string.Empty;
            return new ArtistryConnectionResultPayload(
                true, $"Connected — {(gpus.Count == 0 ? "Unknown GPU" : string.Join(", ", gpus))}{vramText}");
        }
        catch (Exception error)
        {
            var message = error.Message ?? "Unknown connection error";
            GD.Print($"[artistry] ComfyUI connection test failed: {message}.");
            return new ArtistryConnectionResultPayload(false, $"Failed: {message}");
        }
    }

    internal Task<ArtistryHeadlessResultPayload> GenerateHeadlessAsync(
        ArtistryHeadlessRequestPayload payload, CancellationToken cancellationToken)
    {
        var optionsJson = payload.Options?.GetRawText() ?? "{}";
        var globals = ArtistryBridge.RobustParse(payload.Globals);
        var globalsJson = JsonSerializer.Serialize(globals);
        var sourceImage = globals.TryGetValue("image", out var image)
            && image.ValueKind == JsonValueKind.String
            ? image.GetString() ?? string.Empty
            : string.Empty;
        var fingerprint = ArtistryBridge.BuildHeadlessFingerprint(
            payload.Prompt, payload.Model, payload.Provider, optionsJson, sourceImage, globalsJson);
        lock (_gate)
        {
            if (_pendingHeadless.TryGetValue(fingerprint, out var pending))
            {
                GD.Print("[artistry] Deduplicating identical headless request.");
                return pending;
            }

            var execution = ExecuteHeadlessAsync(payload, globals, cancellationToken);
            _pendingHeadless[fingerprint] = execution;
            _ = execution.ContinueWith(
                _ =>
                {
                    lock (_gate)
                    {
                        _pendingHeadless.Remove(fingerprint);
                    }
                },
                TaskScheduler.Default);
            return execution;
        }
    }

    private async Task<ArtistryHeadlessResultPayload> ExecuteHeadlessAsync(
        ArtistryHeadlessRequestPayload payload,
        Dictionary<string, JsonElement> globals,
        CancellationToken cancellationToken)
    {
        try
        {
            var requested = (payload.Provider ?? _config.Current.Provider ?? ArtistryConfigStore.DefaultProvider)
                .Trim().ToLowerInvariant();
            if (requested == ArtistryContracts.DisabledProvider)
            {
                throw new InvalidOperationException("Artistry provider is disabled.");
            }

            if (!_providers.TryGetValue(requested, out var provider))
            {
                throw new InvalidOperationException($"Provider '{requested}' not found.");
            }

            if (globals.Count > 0)
            {
                await provider.InitializeAsync(globals, cancellationToken);
            }

            var options = ArtistryBridge.RobustParse(payload.Options);
            var request = new ArtistryRequest(
                payload.Prompt,
                ArtistryBridge.ExtraString(options, "negativePrompt"),
                ArtistryBridge.GlobalsNumber(options, "width"),
                ArtistryBridge.GlobalsNumber(options, "height"),
                payload.Model,
                new Dictionary<string, JsonElement>(options, StringComparer.Ordinal)
                {
                    ["image"] = imageElement(globals),
                    ["internalJobId"] = JsonSerializer.SerializeToElement(
                        $"headless:{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}:{Guid.NewGuid():N}"),
                });
            var job = await provider.GenerateAsync(request, cancellationToken);
            var status = await WaitForJobAsync(provider, job.JobId, cancellationToken);
            if (status.Status != ArtistryJobStatuses.Succeeded)
            {
                throw new InvalidOperationException(status.Error ?? "Generation failed");
            }

            var base64 = status.ImageUrl is { } imageUrl
                ? await DownloadImageAsBase64Async(imageUrl, cancellationToken)
                : null;
            return new ArtistryHeadlessResultPayload(status.ImageUrl, base64, null);
        }
        catch (Exception error)
        {
            return new ArtistryHeadlessResultPayload(null, null, error.Message ?? "Unknown generation error");
        }

        static JsonElement imageElement(Dictionary<string, JsonElement> globals)
        {
            return globals.TryGetValue("image", out var image)
                ? image
                : JsonSerializer.SerializeToElement((string?)null);
        }
    }

    private async Task<ArtistryJobStatus> WaitForJobAsync(
        IArtistryProvider provider, string jobId, CancellationToken cancellationToken)
    {
        if (provider.SupportsJobCallback)
        {
            var completion = new TaskCompletionSource<ArtistryJobStatus>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            provider.SetJobCallback(jobId, status =>
            {
                if (status.Status is ArtistryJobStatuses.Succeeded or ArtistryJobStatuses.Failed)
                {
                    completion.TrySetResult(status);
                }
            });
            using var timeout = new CancellationTokenSource(HeadlessTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using var registration = linked.Token.Register(() => completion.TrySetException(
                new TimeoutException("Image generation timed out after 5 minutes.")));
            return await completion.Task;
        }

        var start = DateTime.UtcNow;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow - start > TimeSpan.FromMilliseconds(HeadlessTimeoutMs))
            {
                throw new TimeoutException("Image generation timed out after 5 minutes.");
            }

            var status = await provider.GetStatusAsync(jobId, cancellationToken);
            if (status.Status is ArtistryJobStatuses.Succeeded or ArtistryJobStatuses.Failed)
            {
                return status;
            }

            await Task.Delay(2000, cancellationToken);
        }
    }

    private async Task<string?> DownloadImageAsBase64Async(string url, CancellationToken cancellationToken)
    {
        try
        {
            if (url.StartsWith("data:", StringComparison.Ordinal))
            {
                return url;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            var bytes = await _http.GetByteArrayAsync(url, linked.Token);
            return $"data:image/png;base64,{Convert.ToBase64String(bytes)}";
        }
        catch (Exception error)
        {
            GD.Print($"[artistry] Failed to download image: {error.Message}.");
            throw;
        }
    }

    private void OnWidgetChanged(WidgetSnapshotPayload snapshot)
    {
        _ = HandleTriggerAsync(snapshot, CancellationToken.None);
    }

    private async Task HandleTriggerAsync(WidgetSnapshotPayload snapshot, CancellationToken cancellationToken)
    {
        try
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(snapshot.ComponentName?.Trim(), "comfy")
                && !StringComparer.OrdinalIgnoreCase.Equals(snapshot.ComponentName?.Trim(), "artistry"))
            {
                return;
            }

            var props = new Dictionary<string, JsonElement>(
                snapshot.ComponentProps ?? new Dictionary<string, JsonElement>(),
                StringComparer.Ordinal);
            var payloadProps = ArtistryBridge.RobustParse(
                props.TryGetValue("payload", out var payloadElement) ? payloadElement : null);
            var overrides = ArtistryBridge.RobustParse(
                props.TryGetValue("_artistryConfig", out var configElement) ? configElement : null);
            var status = props.TryGetValue("status", out var statusElement)
                && statusElement.ValueKind == JsonValueKind.String
                ? statusElement.GetString()
                : null;
            string? prompt = null;
            if (payloadProps.TryGetValue("prompt", out var payloadPrompt)
                && payloadPrompt.ValueKind == JsonValueKind.String)
            {
                prompt = payloadPrompt.GetString();
            }

            if (string.IsNullOrEmpty(prompt)
                && props.TryGetValue("prompt", out var rootPrompt)
                && rootPrompt.ValueKind == JsonValueKind.String)
            {
                prompt = rootPrompt.GetString();
            }

            var configGlobals = ArtistryBridge.RobustParse(
                overrides.TryGetValue("globals", out var globalsElement) ? globalsElement : null);
            if (configGlobals.Count == 0)
            {
                // Older widget payloads send Globals; dropping it now would break them.
                configGlobals = ArtistryBridge.RobustParse(
                    overrides.TryGetValue("Globals", out var legacy) ? legacy : null);
            }

            var providerId = !string.IsNullOrWhiteSpace(ArtistryBridge.ExtraString(overrides, "provider"))
                ? ArtistryBridge.ExtraString(overrides, "provider")!
                : _cardDefaults.Provider
                    ?? _config.Current.Provider
                    ?? ArtistryConfigStore.DefaultProvider;
            if (providerId == ArtistryContracts.DisabledProvider)
            {
                GD.Print($"[artistry] Provider is 'none'. Bypassing generation for widget: {snapshot.Id}.");
                return;
            }

            var options = ArtistryBridge.RobustParse(
                overrides.TryGetValue("options", out var optionsElement) ? optionsElement : null);
            foreach (var pair in _cardDefaults.Options ?? new Dictionary<string, JsonElement>())
            {
                options.TryAdd(pair.Key, pair.Value);
            }

            string? remixId = null;
            if (payloadProps.TryGetValue("remixId", out var payloadRemix)
                && payloadRemix.ValueKind == JsonValueKind.String)
            {
                remixId = payloadRemix.GetString();
            }

            remixId ??= props.TryGetValue("remixId", out var rootRemix)
                && rootRemix.ValueKind == JsonValueKind.String
                ? rootRemix.GetString()
                : null;
            remixId ??= options.TryGetValue("remixId", out var optionsRemix)
                && optionsRemix.ValueKind == JsonValueKind.String
                ? optionsRemix.GetString()
                : null;
            if (string.IsNullOrEmpty(remixId) && status == "generating" && string.IsNullOrEmpty(prompt))
            {
                remixId = ArtistryContracts.DefaultRemixId;
            }

            var mode = props.TryGetValue("mode", out var modeElement)
                && modeElement.ValueKind == JsonValueKind.String
                ? modeElement.GetString()
                : null;
            mode ??= string.IsNullOrEmpty(remixId) ? "generate" : "remix";
            var fingerprint = $"{mode}:{remixId ?? string.Empty}:{prompt ?? string.Empty}";
            lock (_gate)
            {
                if (status != "generating"
                    || (_lastTrigger.TryGetValue(snapshot.Id, out var last) && last == fingerprint)
                    || (string.IsNullOrEmpty(prompt) && string.IsNullOrEmpty(remixId)))
                {
                    return;
                }

                _lastTrigger[snapshot.Id] = fingerprint;
            }

            GD.Print($"[artistry] Trigger detected [{snapshot.Id}]: {fingerprint} | Mode: {mode} | Provider: {providerId}.");
            var runId = $"{snapshot.Id}:{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}:{Guid.NewGuid():N}";
            lock (_gate)
            {
                _activeRuns[snapshot.Id] = runId;
            }

            if (!_providers.TryGetValue(providerId, out var provider))
            {
                GD.Print($"[artistry] Provider '{providerId}' not found.");
                UpdateWidgetProps(snapshot.Id, new Dictionary<string, object?>
                {
                    ["status"] = "error",
                    ["actionLabel"] = $"Provider '{providerId}' not available",
                });
                return;
            }

            var activeGlobals = configGlobals.Count > 0
                ? configGlobals
                : _cardDefaults.Globals ?? _config.Current.Globals;
            if (activeGlobals.Count > 0)
            {
                await provider.InitializeAsync(activeGlobals, cancellationToken);
            }

            var model = ArtistryBridge.ExtraString(overrides, "model") ?? _cardDefaults.Model;
            var prefix = ArtistryBridge.ExtraString(overrides, "promptPrefix") ?? _cardDefaults.PromptPrefix;
            var extra = new Dictionary<string, JsonElement>(options, StringComparer.Ordinal);
            foreach (var pair in props)
            {
                extra.TryAdd(pair.Key, pair.Value);
            }

            foreach (var pair in payloadProps)
            {
                extra[pair.Key] = pair.Value;
            }

            extra["internalJobId"] = JsonSerializer.SerializeToElement(runId);
            if (!string.IsNullOrEmpty(remixId))
            {
                extra["remixId"] = JsonSerializer.SerializeToElement(remixId);
            }

            var request = new ArtistryRequest(
                string.IsNullOrEmpty(prefix) ? prompt ?? string.Empty : $"{prefix} {prompt}",
                ArtistryBridge.ExtraString(options, "negativePrompt"),
                ArtistryBridge.GlobalsNumber(options, "width"),
                ArtistryBridge.GlobalsNumber(options, "height"),
                model,
                extra);
            if (provider.SupportsJobCallback)
            {
                provider.SetJobCallback(runId, statusUpdate => OnProviderStatus(snapshot.Id, runId, statusUpdate));
            }

            var job = await provider.GenerateAsync(request, cancellationToken);
            if (!provider.SupportsJobCallback)
            {
                await PollTriggerAsync(provider, snapshot.Id, runId, job.JobId, cancellationToken);
            }
        }
        catch (Exception error)
        {
            var message = error.Message ?? "Unknown generation error";
            GD.Print($"[artistry] Generation failed: {message}.");
            lock (_gate)
            {
                _lastTrigger.Remove(snapshot.Id);
            }

            UpdateWidgetProps(snapshot.Id, new Dictionary<string, object?>
            {
                ["status"] = "error",
                ["actionLabel"] = message,
            });
        }
    }

    private void OnProviderStatus(string widgetId, string runId, ArtistryJobStatus status)
    {
        lock (_gate)
        {
            if (!_activeRuns.TryGetValue(widgetId, out var active) || active != runId)
            {
                return;
            }
        }

        if (status.Status == ArtistryJobStatuses.Succeeded)
        {
            GD.Print($"[artistry] Job complete (via callback) for {widgetId}. Sending final status: done.");
            UpdateWidgetProps(widgetId, MergeStatus(status, done: true));
        }
        else if (status.Status == ArtistryJobStatuses.Failed)
        {
            GD.Print($"[artistry] Job failed (via callback) for {widgetId}. Preserving error status.");
            UpdateWidgetProps(widgetId, MergeStatus(status, done: false));
        }
        else
        {
            UpdateWidgetProps(widgetId, MergeStatus(status, done: false));
        }
    }

    private async Task PollTriggerAsync(
        IArtistryProvider provider, string widgetId, string runId, string jobId,
        CancellationToken cancellationToken)
    {
        var start = DateTime.UtcNow;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow - start > TimeSpan.FromMinutes(5))
            {
                GD.Print($"[artistry] Job {jobId} timed out after 5 minutes.");
                UpdateWidgetProps(widgetId, new Dictionary<string, object?>
                {
                    ["status"] = "error",
                    ["actionLabel"] = "Generation timed out",
                });
                return;
            }

            lock (_gate)
            {
                if (!_activeRuns.TryGetValue(widgetId, out var active) || active != runId)
                {
                    GD.Print($"[artistry] Stale polling loop detected for {widgetId}. Aborting background task.");
                    return;
                }
            }

            ArtistryJobStatus status;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                status = await provider.GetStatusAsync(jobId, linked.Token);
            }
            catch (Exception)
            {
                await Task.Delay(2000, cancellationToken);
                continue;
            }

            if (status.Status is ArtistryJobStatuses.Succeeded or ArtistryJobStatuses.Failed)
            {
                OnProviderStatus(widgetId, runId, status);
                return;
            }

            UpdateWidgetProps(widgetId, MergeStatus(status, done: false));
            await Task.Delay(2000, cancellationToken);
        }
    }

    private Dictionary<string, object?> MergeStatus(ArtistryJobStatus status, bool done)
    {
        var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (status.Progress is { } progress)
        {
            merged["progress"] = progress;
        }

        if (status.ImageUrl is not null)
        {
            merged["imageUrl"] = status.ImageUrl;
        }

        if (status.Error is not null)
        {
            merged["status"] = "error";
            merged["actionLabel"] = status.Error;
        }
        else if (status.ActionLabel is not null)
        {
            merged["actionLabel"] = status.ActionLabel;
        }

        if (done)
        {
            merged["status"] = "done";
            merged["progress"] = 100d;
            merged["actionLabel"] = null;
        }

        return merged;
    }

    private void UpdateWidgetProps(string widgetId, Dictionary<string, object?> statusUpdate)
    {
        // Provider callbacks and poll loops run on background threads while Godot
        // windows only accept calls on the main thread. Queue the whole
        // read-modify-write so WidgetWindowManager.Process applies it on its thread.
        _widgets.Defer(() =>
        {
            var existing = _widgets.GetSnapshot(widgetId);
            if (existing is null)
            {
                return;
            }

            var merged = new Dictionary<string, JsonElement>(existing.ComponentProps, StringComparer.Ordinal);
            foreach (var pair in statusUpdate)
            {
                if (pair.Value is null)
                {
                    merged.Remove(pair.Key);
                    continue;
                }

                merged[pair.Key] = JsonSerializer.SerializeToElement(pair.Value);
            }

            try
            {
                _widgets.Update(new WidgetMutationPayload(
                    widgetId, null, merged, null, null, null, null));
            }
            catch (Exception error)
            {
                // The widget may close mid-generation; that settles the run, not the host.
                GD.Print($"[artistry] Could not update widget {widgetId}: {error.Message}.");
            }
        });
    }

    private sealed class Binding(IDisposable first, IDisposable second, IDisposable third, ArtistryBridgeService owner)
        : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            first.Dispose();
            second.Dispose();
            third.Dispose();
        }
    }
}
