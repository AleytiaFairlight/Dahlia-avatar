using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;
using Godot;
using NetHttpClient = System.Net.Http.HttpClient;

internal sealed record ArtistryJob(string JobId, string ProviderJobId);
internal sealed record ArtistryJobStatus(
    string Status,
    double? Progress,
    string? ImageUrl,
    string? Error,
    string? ActionLabel);
internal sealed record ArtistryRequest(
    string Prompt,
    string? NegativePrompt,
    double? Width,
    double? Height,
    string? Model,
    Dictionary<string, JsonElement>? Extra);
internal sealed record ArtistryHeadlessRequestPayload(
    string Prompt,
    string? Model,
    string? Provider,
    JsonElement? Options,
    JsonElement? Globals);
internal sealed record ArtistryHeadlessResultPayload(
    string? ImageUrl,
    string? Base64,
    string? Error);
internal sealed record ArtistrySyncPayload(
    string? Provider,
    JsonElement? Globals,
    string? Model,
    string? PromptPrefix,
    JsonElement? Options);
internal sealed record ArtistryTestRequestPayload(string Url);
internal sealed record ArtistryConnectionResultPayload(bool Ok, string? Info);

internal static class ArtistryJobStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// Artistry invoke contracts. Mirrors the artistry entries of @proj-airi/stage-shared:
/// artistryGenerateHeadless, artistrySyncConfig, and artistryTestComfyUIConnection.
/// </summary>
internal static class ArtistryContracts
{
    public const string DefaultRemixId = "48250602";
    public const string DisabledProvider = "none";
    public const string DefaultProvider = "none";

    public static readonly InvokeEventDefinition<ArtistryHeadlessResultPayload, ArtistryHeadlessRequestPayload> GenerateHeadless =
        new("eventa:invoke:electron:artistry:generate-headless");
    public static readonly InvokeEventDefinition<EmptyPayload, ArtistrySyncPayload> SyncConfig =
        new("eventa:invoke:electron:artistry:sync-config");
    public static readonly InvokeEventDefinition<ArtistryConnectionResultPayload, ArtistryTestRequestPayload> TestComfyUIConnection =
        new("eventa:invoke:electron:artistry:test-comfyui-connection");

    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                GenerateHeadless,
                ArtistryJsonContext.Default.ArtistryHeadlessResultPayload,
                ArtistryJsonContext.Default.ArtistryHeadlessRequestPayload)
            .RegisterInvoke(
                SyncConfig,
                AiriDesktopJsonContext.Default.EmptyPayload,
                ArtistryJsonContext.Default.ArtistrySyncPayload)
            .RegisterInvoke(
                TestComfyUIConnection,
                ArtistryJsonContext.Default.ArtistryConnectionResultPayload,
                ArtistryJsonContext.Default.ArtistryTestRequestPayload);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ArtistryHeadlessRequestPayload))]
[JsonSerializable(typeof(ArtistryHeadlessResultPayload))]
[JsonSerializable(typeof(ArtistrySyncPayload))]
[JsonSerializable(typeof(ArtistryTestRequestPayload))]
[JsonSerializable(typeof(ArtistryConnectionResultPayload))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class ArtistryJsonContext : JsonSerializerContext;

/// <summary>
/// Abstract image generation provider. Mirrors providers/base.ts in the Electron host.
/// </summary>
internal interface IArtistryProvider
{
    string Id { get; }
    string Name { get; }
    bool SupportsJobCallback { get; }
    Task InitializeAsync(Dictionary<string, JsonElement>? globals, CancellationToken cancellationToken);
    Task<ArtistryJob> GenerateAsync(ArtistryRequest request, CancellationToken cancellationToken);
    Task<ArtistryJobStatus> GetStatusAsync(string jobId, CancellationToken cancellationToken);
    void SetJobCallback(string jobId, Action<ArtistryJobStatus> callback);
}

internal abstract class ArtistryProviderBase : IArtistryProvider
{
    private readonly Dictionary<string, ArtistryJobStatus> _results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<ArtistryJobStatus>> _callbacks = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual bool SupportsJobCallback => true;
    public virtual Task InitializeAsync(Dictionary<string, JsonElement>? globals, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public abstract Task<ArtistryJob> GenerateAsync(ArtistryRequest request, CancellationToken cancellationToken);

    public virtual Task<ArtistryJobStatus> GetStatusAsync(string jobId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_results.TryGetValue(jobId, out var status)
                ? status
                : new ArtistryJobStatus(ArtistryJobStatuses.Queued, null, null, null, null));
        }
    }

    public void SetJobCallback(string jobId, Action<ArtistryJobStatus> callback)
    {
        ArtistryJobStatus? current = null;
        lock (_gate)
        {
            _callbacks[jobId] = callback;
            _results.TryGetValue(jobId, out current);
        }

        if (current is not null)
        {
            callback(current);
        }
    }

    protected void UpdateStatus(string jobId, ArtistryJobStatus status)
    {
        Action<ArtistryJobStatus>? callback;
        lock (_gate)
        {
            _results[jobId] = status;
            _callbacks.TryGetValue(jobId, out callback);
        }

        callback?.Invoke(status);
    }

    protected void Forget(string jobId)
    {
        lock (_gate)
        {
            _callbacks.Remove(jobId);
            _results.Remove(jobId);
        }
    }

    protected void ForgetAfter(string jobId, TimeSpan delay)
    {
        _ = Task.Delay(delay).ContinueWith(
            _ => Forget(jobId),
            TaskScheduler.Default);
    }
}

/// <summary>
/// ComfyUI (local) provider. Mirrors providers/comfyui.ts in the Electron host.
/// </summary>
internal sealed class ComfyUIArtistryProvider : ArtistryProviderBase
{
    private const int PollIntervalMs = 5000;
    private const int PollTimeoutMs = 1000 * 60 * 5;

    private readonly NetHttpClient _http;
    private string _serverUrl = "http://localhost:8188";
    private JsonElement _savedWorkflows;
    private string _activeWorkflowId = string.Empty;

    public ComfyUIArtistryProvider(NetHttpClient http)
    {
        _http = http;
    }

    public override string Id => "comfyui";
    public override string Name => "ComfyUI (Local)";

    public override Task InitializeAsync(Dictionary<string, JsonElement>? globals, CancellationToken cancellationToken)
    {
        if (globals is null)
        {
            return Task.CompletedTask;
        }

        if (globals.TryGetValue("comfyuiServerUrl", out var serverUrl)
            && serverUrl.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(serverUrl.GetString()))
        {
            _serverUrl = serverUrl.GetString()!.TrimEnd('/');
        }

        if (globals.TryGetValue("comfyuiSavedWorkflows", out var workflows))
        {
            _savedWorkflows = workflows;
        }

        if (globals.TryGetValue("comfyuiActiveWorkflow", out var active)
            && active.ValueKind == JsonValueKind.String)
        {
            _activeWorkflowId = active.GetString() ?? string.Empty;
        }

        return Task.CompletedTask;
    }

    public override Task<ArtistryJob> GenerateAsync(ArtistryRequest request, CancellationToken cancellationToken)
    {
        var jobId = ArtistryBridge.ExtraString(request.Extra, "internalJobId")
            ?? Guid.NewGuid().ToString("N");
        var templateId = ArtistryBridge.ExtraString(request.Extra, "template")
            ?? request.Model
            ?? _activeWorkflowId;
        var template = FindTemplate(templateId);
        if (template is null)
        {
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Failed, null, null,
                "No workflow template configured. Upload a workflow in Settings > Providers > ComfyUI.",
                "Error: No workflow configured"));
            return Task.FromResult(new ArtistryJob(jobId, jobId));
        }

        _ = PollForResultAsync(jobId, template.Value, request, cancellationToken);
        return Task.FromResult(new ArtistryJob(jobId, jobId));
    }

    private JsonElement? FindTemplate(string templateId)
    {
        if (_savedWorkflows.ValueKind != JsonValueKind.Array
            || string.IsNullOrEmpty(templateId))
        {
            return null;
        }

        foreach (var workflow in _savedWorkflows.EnumerateArray())
        {
            if (workflow.ValueKind == JsonValueKind.Object
                && workflow.TryGetProperty("id", out var id)
                && id.GetString() == templateId)
            {
                return workflow;
            }
        }

        return null;
    }

    private async Task PollForResultAsync(
        string jobId, JsonElement template, ArtistryRequest request, CancellationToken cancellationToken)
    {
        try
        {
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Running, null, null, null, "Preparing workflow..."));
            var extraJson = JsonSerializer.Serialize(request.Extra ?? new Dictionary<string, JsonElement>());
            template.TryGetProperty("workflow", out var workflowElement);
            var workflowJson = workflowElement.ValueKind == JsonValueKind.Undefined
                ? "{}"
                : workflowElement.GetRawText();
            var hasImagePlaceholder = extraJson.Contains("{{IMAGE}}") || workflowJson.Contains("{{IMAGE}}");
            var hasPromptPlaceholder = extraJson.Contains("{{PROMPT}}") || workflowJson.Contains("{{PROMPT}}");

            var uploadedImageName = string.Empty;
            var sourceImage = ArtistryBridge.ExtraString(request.Extra, "image");
            if (hasImagePlaceholder && !string.IsNullOrEmpty(sourceImage))
            {
                UpdateStatus(jobId, new ArtistryJobStatus(
                    ArtistryJobStatuses.Running, null, null, null, "Uploading texture to ComfyUI..."));
                try
                {
                    uploadedImageName = await UploadImageAsync(sourceImage, cancellationToken);
                }
                catch (Exception error)
                {
                    GD.Print($"[artistry] ComfyUI texture upload failed: {error.Message}");
                }
            }

            template.TryGetProperty("exposedFields", out var exposedElement);
            var resolved = ArtistryBridge.ApplyWorkflowOverrides(
                workflowElement, exposedElement, request);
            if (hasImagePlaceholder || hasPromptPlaceholder)
            {
                var replacements = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["{{PROMPT}}"] = request.Prompt ?? string.Empty,
                };
                if (!string.IsNullOrEmpty(uploadedImageName))
                {
                    replacements["{{IMAGE}}"] = uploadedImageName;
                }

                resolved = ArtistryBridge.ReplacePlaceholders(resolved, replacements);
            }

            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Running, null, null, null, "Queuing in ComfyUI..."));
            using var queueTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var queueLinked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, queueTimeout.Token);
            using var queueContent = new StringContent(
                JsonSerializer.Serialize(new { prompt = resolved }),
                Encoding.UTF8,
                "application/json");
            using var queueResp = await _http.PostAsync(
                $"{_serverUrl}/prompt", queueContent, queueLinked.Token);
            if (!queueResp.IsSuccessStatusCode)
            {
                var body = await queueResp.Content.ReadAsStringAsync(cancellationToken);
                throw new InvalidOperationException($"Workflow error: {body[..Math.Min(200, body.Length)]}");
            }

            using var queueDoc = JsonDocument.Parse(
                await queueResp.Content.ReadAsStringAsync(cancellationToken));
            if (!queueDoc.RootElement.TryGetProperty("prompt_id", out var promptIdElement)
                || promptIdElement.GetString() is not { } promptId)
            {
                throw new InvalidOperationException("ComfyUI returned no prompt_id");
            }

            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Running, null, null, null, "Generating..."));
            var start = DateTime.UtcNow;
            var attempt = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(PollIntervalMs, cancellationToken);
                attempt++;
                if (DateTime.UtcNow - start > TimeSpan.FromMilliseconds(PollTimeoutMs))
                {
                    throw new TimeoutException("Generation timed out after 5 minutes");
                }

                using var historyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var historyLinked = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, historyTimeout.Token);
                using var historyResp = await _http.GetAsync(
                    $"{_serverUrl}/history/{Uri.EscapeDataString(promptId)}", historyLinked.Token);
                if (!historyResp.IsSuccessStatusCode)
                {
                    continue;
                }

                using var historyDoc = JsonDocument.Parse(
                    await historyResp.Content.ReadAsStringAsync(cancellationToken));
                if (!historyDoc.RootElement.TryGetProperty(promptId, out var entry))
                {
                    continue;
                }

                var imageUrl = ArtistryBridge.FindHistoryImage(entry, _serverUrl);
                if (imageUrl is not null)
                {
                    UpdateStatus(jobId, new ArtistryJobStatus(
                        ArtistryJobStatuses.Succeeded, 100, imageUrl, null, null));
                    break;
                }

                // The job settled without images: retry the history read once before failing,
                // mirroring the Electron race-condition guard.
                await Task.Delay(1000, cancellationToken);
                using var retryResp = await _http.GetAsync(
                    $"{_serverUrl}/history/{Uri.EscapeDataString(promptId)}", historyLinked.Token);
                if (!retryResp.IsSuccessStatusCode)
                {
                    continue;
                }

                using var retryDoc = JsonDocument.Parse(
                    await retryResp.Content.ReadAsStringAsync(cancellationToken));
                if (retryDoc.RootElement.TryGetProperty(promptId, out var retryEntry)
                    && ArtistryBridge.FindHistoryImage(retryEntry, _serverUrl) is { } retryUrl)
                {
                    UpdateStatus(jobId, new ArtistryJobStatus(
                        ArtistryJobStatuses.Succeeded, 100, retryUrl, null, null));
                    break;
                }

                UpdateStatus(jobId, new ArtistryJobStatus(
                    ArtistryJobStatuses.Failed, null, null,
                    "Job completed but no images were generated",
                    "Error: No images generated"));
                break;
            }
        }
        catch (Exception error)
        {
            var message = error.Message ?? "Unknown generation error";
            GD.Print($"[artistry] ComfyUI generation failed for job {jobId}: {message}");
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Failed, null, null, message,
                $"Error: {(message.Length > 50 ? message[..50] + "..." : message)}"));
        }
        finally
        {
            ForgetAfter(jobId, TimeSpan.FromSeconds(10));
        }
    }

    private async Task<string> UploadImageAsync(string base64Data, CancellationToken cancellationToken)
    {
        var cleaned = base64Data.Contains("base64,", StringComparison.Ordinal)
            ? base64Data[(base64Data.IndexOf("base64,", StringComparison.Ordinal) + 7)..]
            : base64Data;
        var bytes = Convert.FromBase64String(cleaned);
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(bytes), "image", $"vhack_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.png" },
            { new StringContent("true"), "overwrite" },
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var response = await _http.PostAsync($"{_serverUrl}/upload/image", form, linked.Token);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"ComfyUI upload failed: {error}");
        }

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return doc.RootElement.GetProperty("name").GetString()
            ?? throw new InvalidOperationException("ComfyUI upload returned no filename.");
    }
}

/// <summary>
/// Replicate.ai (cloud) provider. Mirrors providers/replicate.ts in the Electron host.
/// Uses the Replicate predictions REST API directly; the host ships no Node SDK.
/// </summary>
internal sealed class ReplicateArtistryProvider : ArtistryProviderBase
{
    private const string ApiBase = "https://api.replicate.com/v1";

    private readonly NetHttpClient _http;
    private string _apiKey = string.Empty;
    private string _defaultModel = "black-forest-labs/flux-schnell";
    private string _aspectRatio = "16:9";
    private int _inferenceSteps = 4;

    public ReplicateArtistryProvider(NetHttpClient http)
    {
        _http = http;
    }

    public override string Id => "replicate";
    public override string Name => "Replicate.ai (Cloud)";
    public override bool SupportsJobCallback => false;

    public override Task InitializeAsync(Dictionary<string, JsonElement>? globals, CancellationToken cancellationToken)
    {
        if (globals is null)
        {
            _apiKey = string.Empty;
            return Task.CompletedTask;
        }

        _apiKey = ArtistryBridge.GlobalsString(globals, "replicateApiKey") ?? string.Empty;
        _defaultModel = ArtistryBridge.GlobalsString(globals, "replicateDefaultModel") ?? _defaultModel;
        _aspectRatio = ArtistryBridge.GlobalsString(globals, "replicateAspectRatio") ?? _aspectRatio;
        var steps = ArtistryBridge.GlobalsNumber(globals, "replicateInferenceSteps");
        if (steps is { } count)
        {
            _inferenceSteps = (int)count;
        }

        return Task.CompletedTask;
    }

    public override Task<ArtistryJob> GenerateAsync(ArtistryRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            throw new InvalidOperationException("Replicate provider is not configured. Missing API Key.");
        }

        var model = (request.Model
            ?? ArtistryBridge.ExtraString(request.Extra, "model")
            ?? _defaultModel).Trim();
        var jobId = ArtistryBridge.ExtraString(request.Extra, "internalJobId")
            ?? Guid.NewGuid().ToString("N");
        var input = ArtistryBridge.BuildReplicateInput(request, _aspectRatio, _inferenceSteps);
        _ = RunGenerationAsync(jobId, model, input, cancellationToken);
        return Task.FromResult(new ArtistryJob(jobId, jobId));
    }

    private async Task RunGenerationAsync(
        string jobId, string model, JsonObject input, CancellationToken cancellationToken)
    {
        try
        {
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Running, null, null, null, "Requesting cloud generation..."));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{ApiBase}/models/{model}/predictions");
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_apiKey}");
            request.Headers.TryAddWithoutValidation("Prefer", "wait");
            request.Content = new StringContent(
                JsonSerializer.Serialize(new { input }), Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, linked.Token);
            var body = await response.Content.ReadAsStringAsync(linked.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Replicate request failed: {body[..Math.Min(200, body.Length)]}");
            }

            using var doc = JsonDocument.Parse(body);
            var imageUrl = ArtistryBridge.FindReplicateImage(doc.RootElement);
            if (imageUrl is null)
            {
                throw new InvalidOperationException("Output does not contain a recognizable image URL.");
            }

            GD.Print($"[artistry] Replicate job {jobId} complete.");
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Succeeded, 100, imageUrl, null, null));
        }
        catch (Exception error)
        {
            var message = error.Message ?? "Unknown generation error";
            GD.Print($"[artistry] Replicate generation failed for {jobId}: {message}");
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Failed, null, null, message,
                $"Error: {(message.Length > 50 ? message[..50] + "..." : message)}"));
        }
        finally
        {
            ForgetAfter(jobId, TimeSpan.FromSeconds(10));
        }
    }
}

/// <summary>
/// Nano Banana (Google AI Studio) provider. Mirrors providers/nanobanana.ts.
/// Uses the Generative Language REST API directly; the host ships no Node SDK.
/// </summary>
internal sealed class NanoBananaArtistryProvider : ArtistryProviderBase
{
    private readonly NetHttpClient _http;
    private string _apiKey = string.Empty;
    private string _defaultModel = "gemini-1.5-flash";
    private string _defaultResolution = "1K";

    public NanoBananaArtistryProvider(NetHttpClient http)
    {
        _http = http;
    }

    public override string Id => "nanobanana";
    public override string Name => "Nano Banana (Google AI Studio)";
    public override bool SupportsJobCallback => false;

    public override Task InitializeAsync(Dictionary<string, JsonElement>? globals, CancellationToken cancellationToken)
    {
        if (globals is not null)
        {
            _apiKey = ArtistryBridge.GlobalsString(globals, "nanobananaApiKey")
                ?? ArtistryBridge.GlobalsString(globals, "apiKey")
                ?? string.Empty;
            _defaultModel = ArtistryBridge.GlobalsString(globals, "nanobananaModel") ?? _defaultModel;
            _defaultResolution = ArtistryBridge.GlobalsString(globals, "nanobananaResolution") ?? _defaultResolution;
        }

        GD.Print($"[artistry] Nano Banana initialized. API key present: {!string.IsNullOrEmpty(_apiKey)}.");
        return Task.CompletedTask;
    }

    public override Task<ArtistryJob> GenerateAsync(ArtistryRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            throw new InvalidOperationException("Nano Banana API Key not configured");
        }

        var jobId = ArtistryBridge.ExtraString(request.Extra, "internalJobId")
            ?? $"nanobanana-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        var model = request.Model ?? _defaultModel;
        var resolution = ArtistryBridge.ExtraString(request.Extra, "resolution") ?? _defaultResolution;
        var image = ArtistryBridge.ExtraString(request.Extra, "image")
            ?? ArtistryBridge.ExtraPath(request.Extra, "providerOptions", "image")
            ?? string.Empty;
        if (image.Contains("base64,", StringComparison.Ordinal))
        {
            image = image[(image.IndexOf("base64,", StringComparison.Ordinal) + 7)..];
        }

        _ = RunGenerationAsync(jobId, model, resolution, request.Prompt ?? string.Empty, image, cancellationToken);
        return Task.FromResult(new ArtistryJob(jobId, jobId));
    }

    private async Task RunGenerationAsync(
        string jobId, string model, string resolution, string prompt, string base64Image,
        CancellationToken cancellationToken)
    {
        try
        {
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Running, null, null, null, "Inscribing with Nano Banana..."));
            var parts = new JsonArray { new JsonObject { ["text"] = prompt } };
            if (!string.IsNullOrEmpty(base64Image))
            {
                parts.Add(new JsonObject
                {
                    ["inlineData"] = new JsonObject
                    {
                        ["mimeType"] = "image/jpeg",
                        ["data"] = base64Image,
                    },
                });
            }

            var body = new JsonObject
            {
                ["contents"] = new JsonArray
                {
                    new JsonObject { ["parts"] = parts },
                },
                ["generationConfig"] = new JsonObject
                {
                    ["responseModalities"] = new JsonArray { "TEXT", "IMAGE" },
                    ["imageConfig"] = new JsonObject
                    {
                        ["aspectRatio"] = "1:1",
                        ["imageSize"] = resolution,
                    },
                },
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(
                $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(_apiKey)}",
                content,
                linked.Token);
            var responseBody = await response.Content.ReadAsStringAsync(linked.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Nano Banana request failed: {responseBody[..Math.Min(200, responseBody.Length)]}");
            }

            using var doc = JsonDocument.Parse(responseBody);
            var dataUrl = ArtistryBridge.FindGeminiImage(doc.RootElement);
            if (dataUrl is null)
            {
                throw new InvalidOperationException("No image data returned from Nano Banana");
            }

            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Succeeded, 100, dataUrl, null, null));
        }
        catch (Exception error)
        {
            var message = error.Message ?? "Unknown generation error";
            GD.Print($"[artistry] Nano Banana generation failed: {message}");
            UpdateStatus(jobId, new ArtistryJobStatus(
                ArtistryJobStatuses.Failed, null, null, message, null));
        }
        finally
        {
            ForgetAfter(jobId, TimeSpan.FromSeconds(10));
        }
    }
}
