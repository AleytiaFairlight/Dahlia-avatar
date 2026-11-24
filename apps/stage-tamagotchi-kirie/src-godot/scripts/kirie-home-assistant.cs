using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eventa;

/// <summary>
/// Home Assistant request rules: what the host stores, and what leaves it.
/// Port of Electron's <c>home-assistant/request.ts</c>: same 15 s timeout,
/// same <c>/api/</c> prefix, same stored-config shape, same "a token belongs
/// to one instance" update rule, same three request shapes, same token
/// preview, same error mapping. No engine calls; safe under the test
/// harness.
/// </summary>
internal sealed record KirieHomeAssistantStoredConfig(string BaseUrl, string Token);

internal static class KirieHomeAssistantRules
{
    public const int RequestTimeoutSeconds = 15;
    public const string ApiPathPrefix = "/api/";

    public const string RejectionAddressChanged = "The address changed. Enter the access token for the new address.";
    public const string RejectionTokenRequired = "Enter a Home Assistant access token.";

    /// <summary>Trims a user-entered base URL and rejects a scheme this process cannot fetch.</summary>
    public static string NormalizeBaseUrl(string value)
    {
        var trimmed = value.Trim().TrimEnd('/');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
        {
            throw new InvalidOperationException($"\"{value}\" is not a valid URL.");
        }

        if (!StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "http")
            && !StringComparer.OrdinalIgnoreCase.Equals(parsed.Scheme, "https"))
        {
            throw new InvalidOperationException("The Home Assistant address must start with http:// or https://.");
        }

        return trimmed;
    }

    /// <summary>
    /// Applies one settings update to the stored configuration. A token
    /// belongs to one instance, so changing the address requires the token
    /// for the new address; an empty address clears both, and an empty
    /// token clears the secret alone.
    /// </summary>
    public static KirieHomeAssistantStoredConfig ResolveConfigUpdate(
        KirieHomeAssistantStoredConfig current,
        HomeAssistantConfigUpdatePayload update)
    {
        var baseUrl = NormalizeBaseUrl(update.BaseUrl);
        if (baseUrl.Length == 0)
        {
            return new KirieHomeAssistantStoredConfig(string.Empty, string.Empty);
        }

        var supplied = update.Token?.Trim() ?? string.Empty;
        if (supplied.Length > 0)
        {
            return new KirieHomeAssistantStoredConfig(baseUrl, supplied);
        }

        if (update.Token is not null)
        {
            return new KirieHomeAssistantStoredConfig(baseUrl, string.Empty);
        }

        if (current.Token.Length == 0)
        {
            throw new InvalidOperationException(RejectionTokenRequired);
        }

        if (!StringComparer.Ordinal.Equals(baseUrl, current.BaseUrl))
        {
            throw new InvalidOperationException(RejectionAddressChanged);
        }

        return new KirieHomeAssistantStoredConfig(baseUrl, current.Token);
    }

    /// <summary>
    /// The only request shapes the client builds. <c>POST /api/template</c>
    /// runs arbitrary Jinja on the host and <c>POST /api/states/{id}</c>
    /// writes a state; the client builds neither, so neither is allowed.
    /// </summary>
    public static bool IsAllowedRequest(string method, string path)
    {
        return (method, path) switch
        {
            ("GET", "/api/states") => true,
            ("GET", var states) when IsEntityPath(states, "/api/states/") => true,
            ("POST", var service) when IsServicePath(service) => true,
            _ => false,
        };
    }

    /// <summary>Rejects a request the client would never build.</summary>
    public static void AssertAllowedRequest(string method, string path)
    {
        if (!IsAllowedRequest(method, path))
        {
            throw new InvalidOperationException(
                $"Home Assistant accepts only the requests this client builds, received \"{method} {path}\".");
        }
    }

    /// <summary>
    /// Builds the URL for one request, and checks the resolved result too,
    /// so a base URL under a subpath keeps that subpath for reverse proxies.
    /// </summary>
    public static Uri ResolveRequestUrl(string baseUrl, string method, string path)
    {
        AssertAllowedRequest(method, path);
        var target = new Uri(baseUrl + path, UriKind.Absolute);
        var basePath = new Uri(baseUrl, UriKind.Absolute).AbsolutePath.TrimEnd('/');
        if (!target.AbsolutePath.StartsWith(basePath + ApiPathPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"A Home Assistant request path must start with {basePath}{ApiPathPrefix}, resolved \"{target.AbsolutePath}\".");
        }

        return target;
    }

    /// <summary>
    /// Builds the mask the settings page shows in place of the stored token:
    /// dots plus the last four characters.
    /// </summary>
    public static string ToTokenPreview(string token)
    {
        if (token.Length == 0)
        {
            return string.Empty;
        }

        return new string('•', 8) + token[^Math.Min(4, token.Length)..];
    }

    public static bool IsEntityPath(string path, string prefix)
    {
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var slug = path[prefix.Length..];
        var dot = slug.IndexOf('.');
        if (dot <= 0 || dot == slug.Length - 1)
        {
            return false;
        }

        return slug.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.')
            && slug.Count(character => character == '.') == 1;
    }

    private static bool IsServicePath(string path)
    {
        const string prefix = "/api/services/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = path[prefix.Length..];
        var slash = rest.IndexOf('/');
        if (slash <= 0 || slash == rest.Length - 1 || rest.Contains("//", StringComparison.Ordinal))
        {
            return false;
        }

        var domain = rest[..slash];
        var service = rest[(slash + 1)..];
        return domain.Length > 0
            && service.Length > 0
            && !service.Contains('/', StringComparison.Ordinal)
            && domain.All(IsSlugChar)
            && service.All(IsSlugChar);
    }

    private static bool IsSlugChar(char character)
    {
        return character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.';
    }
}

/// <summary>
/// Home Assistant service: owns the address and token, answers the
/// settings channels, and proxies the allowlisted renderer requests.
/// Port of Electron's <c>home-assistant/index.ts</c>: same persisted
/// document (<c>home-assistant-v1.json</c>), same get/set/request channels,
/// same expectBaseUrl move check, same bearer auth and timeout.
/// The host uses a plain (unguarded) HTTP client on purpose: these calls
/// target the user's LAN instance, which the Dahlia network allowlist
/// would otherwise refuse.
/// </summary>
internal sealed class KirieHomeAssistantService : IDisposable
{
    public const string FileName = "home-assistant-v1.json";

    private readonly string _path;
    private readonly HttpClient _http;
    private bool _disposed;

    public KirieHomeAssistantService(string userDataDir, HttpClient? http = null)
    {
        _path = Path.Combine(userDataDir, FileName);
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(KirieHomeAssistantRules.RequestTimeoutSeconds) };
    }

    public IDisposable Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new DisposableGroup(
            context.RegisterInvokeHandler(
                KiriePluginEvents.HomeAssistantGetConfig,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(ToPublic(Read()))),
            context.RegisterInvokeHandler(
                KiriePluginEvents.HomeAssistantSetConfig,
                (HomeAssistantConfigUpdatePayload update, CancellationToken _) =>
                    Task.FromResult(ToPublic(Set(update)))),
            context.RegisterInvokeHandler(
                KiriePluginEvents.HomeAssistantRequest,
                (HomeAssistantRequestPayload input, CancellationToken _) => RequestAsync(input)));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _http.Dispose();
    }

    internal KirieHomeAssistantStoredConfig Read()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new KirieHomeAssistantStoredConfig(string.Empty, string.Empty);
            }

            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            var root = document.RootElement;
            var baseUrl = root.TryGetProperty("baseUrl", out var baseUrlElement) ? baseUrlElement.GetString() ?? string.Empty : string.Empty;
            var token = root.TryGetProperty("token", out var tokenElement) ? tokenElement.GetString() ?? string.Empty : string.Empty;
            return new KirieHomeAssistantStoredConfig(baseUrl, token);
        }
        catch
        {
            return new KirieHomeAssistantStoredConfig(string.Empty, string.Empty);
        }
    }

    internal KirieHomeAssistantStoredConfig Set(HomeAssistantConfigUpdatePayload update)
    {
        var next = KirieHomeAssistantRules.ResolveConfigUpdate(Read(), update);
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var node = new JsonObject { ["baseUrl"] = next.BaseUrl, ["token"] = next.Token };
        File.WriteAllText(_path, node.ToJsonString() + "\n");
        return next;
    }

    internal static HomeAssistantPublicConfigPayload ToPublic(KirieHomeAssistantStoredConfig current)
    {
        return new HomeAssistantPublicConfigPayload(
            current.BaseUrl,
            current.Token.Length > 0,
            KirieHomeAssistantRules.ToTokenPreview(current.Token));
    }

    private async Task<JsonElement> RequestAsync(HomeAssistantRequestPayload input)
    {
        var current = Read();
        if (current.BaseUrl.Length == 0)
        {
            throw new InvalidOperationException("Home Assistant is not configured yet. Ask the user to set the address and token in settings.");
        }

        if (current.Token.Length == 0)
        {
            throw new InvalidOperationException("Home Assistant has no access token yet. Ask the user to add one in settings.");
        }

        if (input.ExpectBaseUrl is not null && !StringComparer.Ordinal.Equals(input.ExpectBaseUrl, current.BaseUrl))
        {
            throw new InvalidOperationException(
                $"The Home Assistant address changed from \"{input.ExpectBaseUrl}\" to \"{current.BaseUrl}\". Ask the user, then read the device again before you change it.");
        }

        var target = KirieHomeAssistantRules.ResolveRequestUrl(current.BaseUrl, input.Method, input.Path);
        using var request = new HttpRequestMessage(
            StringComparer.Ordinal.Equals(input.Method, "POST") ? HttpMethod.Post : HttpMethod.Get,
            target);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", current.Token);
        if (StringComparer.Ordinal.Equals(input.Method, "POST") && input.Body.HasValue)
        {
            request.Content = new StringContent(input.Body.Value.GetRawText(), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            throw ToNetworkError(current.BaseUrl, error);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw ToRequestError(response, text);
            }

            if (text.Length == 0)
            {
                return JsonDocument.Parse("null").RootElement;
            }

            try
            {
                return JsonDocument.Parse(text).RootElement;
            }
            catch
            {
                return JsonDocument.Parse(JsonSerializer.Serialize(text)).RootElement;
            }
        }
    }

    public static InvalidOperationException ToRequestError(HttpResponseMessage response, string body)
    {
        string detail = body;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                detail = message.GetString() ?? string.Empty;
            }
        }
        catch
        {
            // The body is not JSON; report it as text.
        }

        if ((int)response.StatusCode == 401)
        {
            return new InvalidOperationException($"Home Assistant rejected the access token (401). {detail}".Trim());
        }

        return new InvalidOperationException($"Home Assistant answered {(int)response.StatusCode} {response.ReasonPhrase}. {detail}".Trim());
    }

    public static InvalidOperationException ToNetworkError(string baseUrl, Exception error)
    {
        var cause = error.InnerException;
        var code = cause?.GetType().Name;
        var detail = cause is null ? string.Empty : $": {cause.Message}";
        var message = $"{error.Message}{(cause is null ? string.Empty : $" ({code}{detail})")}";
        return new InvalidOperationException($"Could not reach Home Assistant at {baseUrl}: {message}", error);
    }
}
