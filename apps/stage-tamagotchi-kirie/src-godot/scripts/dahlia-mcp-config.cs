using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Kirie's MCP server configuration: one entry of <c>mcp.json</c> (next to
/// the host log, under <c>OS.GetUserDataDir()</c>). The transport follows the
/// fields that are present: <c>command</c> spawns a child process over stdio,
/// <c>url</c> reaches a remote server over streamable HTTP (parsed, but not
/// started: the Kirie host has no HTTP transport yet).
///
/// Port of Electron's <c>src/shared/mcp-config.ts</c>
/// (<c>electronMcpServerConfigSchema</c>, <c>electronMcpConfigSchema</c>,
/// <c>isHttpUrl</c>, <c>isHttpServerConfig</c>,
/// <c>parseElectronMcpConfigText</c>, <c>formatElectronMcpConfigIssues</c>):
/// the same strict shapes (unknown fields are rejected, like Zod
/// <c>.strict()</c>), the same http(s)-only endpoint rule, and the same
/// <c>path: message</c> error text.
/// </summary>
internal sealed class KirieMcpServerConfig
{
    public bool IsHttp => Url is not null;

    public string Command { get; set; } = string.Empty;

    public List<string> Args { get; set; } = new();

    public Dictionary<string, string> Env { get; set; } = new(StringComparer.Ordinal);

    public string? Cwd { get; set; }

    public string? Url { get; set; }

    public Dictionary<string, string>? Headers { get; set; }

    public bool Enabled { get; set; } = true;
}

/// <summary>The validated <c>mcp.json</c> file: the servers plus the bundled Terminal switch.</summary>
internal sealed class KirieMcpConfigFile
{
    public bool TerminalEnabled { get; set; }

    public Dictionary<string, string> ToolExposure { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, KirieMcpServerConfig> Servers { get; set; } = new(StringComparer.Ordinal);
}

internal static class KirieMcpConfigParser
{
    /// <summary>One absolute <c>http</c> or <c>https</c> URL. A <c>file:</c> or <c>data:</c> URL would turn a pasted config into a local read primitive.</summary>
    public static bool IsHttpUrl(string value)
    {
        try
        {
            var url = new Uri(value);
            return url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Parses JSON text into a validated MCP config file. Throws
    /// <see cref="InvalidDataException"/> naming each bad path, like
    /// <c>formatElectronMcpConfigIssues</c> does.
    /// </summary>
    public static KirieMcpConfigFile ParseConfigText(string text)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"invalid JSON: {error.Message}");
        }

        return ParseConfig(root);
    }

    internal static KirieMcpConfigFile ParseConfig(JsonNode? root)
    {
        if (root is not JsonObject config)
            throw new InvalidDataException("<root>: must be an object with mcpServers");

        RejectUnknown(config, ["terminalEnabled", "toolExposure", "mcpServers"], "<root>");

        var file = new KirieMcpConfigFile();
        if (config["terminalEnabled"] is JsonNode terminal)
        {
            if (terminal is not JsonValue terminalValue || !terminalValue.TryGetValue<bool>(out var enabled))
                throw new InvalidDataException("terminalEnabled: must be a boolean");
            file.TerminalEnabled = enabled;
        }

        if (config["toolExposure"] is JsonNode exposure)
        {
            if (exposure is not JsonObject overrides)
                throw new InvalidDataException("toolExposure: must be an object");
            foreach (var (name, mode) in overrides)
            {
                var value = mode?.GetValue<string>();
                if (value is not ("disabled" or "direct" or "router-only"))
                    throw new InvalidDataException($"toolExposure.{name}: must be disabled, direct or router-only");
                file.ToolExposure[name] = value;
            }
        }

        if (config["mcpServers"] is not JsonObject servers)
            throw new InvalidDataException("mcpServers: must be an object of server entries");
        foreach (var (name, entry) in servers)
        {
            if (entry is not JsonObject server)
                throw new InvalidDataException($"mcpServers.{name}: must be an object");
            file.Servers[name] = ParseServer(name, server);
        }

        return file;
    }

    private static KirieMcpServerConfig ParseServer(string name, JsonObject server)
    {
        var path = $"mcpServers.{name}";
        var parsed = new KirieMcpServerConfig();

        var enabled = server["enabled"];
        if (enabled is not null)
        {
            if (enabled is not JsonValue enabledValue || !enabledValue.TryGetValue<bool>(out var flag))
                throw new InvalidDataException($"{path}.enabled: must be a boolean");
            parsed.Enabled = flag;
        }

        if (server["url"] is not null)
        {
            RejectUnknown(server, ["url", "headers", "enabled"], path);
            var url = server["url"]?.GetValue<string>() ?? string.Empty;
            if (url.Length == 0 || !IsHttpUrl(url))
                throw new InvalidDataException($"{path}.url: must be an absolute http or https URL");
            parsed.Url = url;
            if (server["headers"] is JsonNode headers)
            {
                if (headers is not JsonObject headerMap)
                    throw new InvalidDataException($"{path}.headers: must be an object");
                parsed.Headers = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, value) in headerMap)
                {
                    if (value?.GetValue<string>() is not string text)
                        throw new InvalidDataException($"{path}.headers.{key}: must be a string");
                    parsed.Headers[key] = text;
                }
            }

            return parsed;
        }

        RejectUnknown(server, ["command", "args", "env", "cwd", "enabled"], path);
        var command = server["command"]?.GetValue<string>() ?? string.Empty;
        if (command.Length == 0)
            throw new InvalidDataException($"{path}.command: must be a non-empty string");
        parsed.Command = command;

        if (server["args"] is JsonNode args)
        {
            if (args is not JsonArray list)
                throw new InvalidDataException($"{path}.args: must be an array of strings");
            foreach (var argument in list)
            {
                if (argument?.GetValue<string>() is not string text)
                    throw new InvalidDataException($"{path}.args: must be an array of strings");
                parsed.Args.Add(text);
            }
        }

        if (server["env"] is JsonNode env)
        {
            if (env is not JsonObject table)
                throw new InvalidDataException($"{path}.env: must be an object");
            foreach (var (key, value) in table)
            {
                if (value?.GetValue<string>() is not string text)
                    throw new InvalidDataException($"{path}.env.{key}: must be a string");
                parsed.Env[key] = text;
            }
        }

        if (server["cwd"] is JsonNode cwd)
        {
            if (cwd?.GetValue<string>() is not string folder)
                throw new InvalidDataException($"{path}.cwd: must be a string");
            parsed.Cwd = folder;
        }

        return parsed;
    }

    private static void RejectUnknown(JsonObject server, string[] allowed, string path)
    {
        foreach (var (key, _) in server)
        {
            if (Array.IndexOf(allowed, key) < 0)
                throw new InvalidDataException($"{path}.{key}: unknown field");
        }
    }

    /// <summary>
    /// The config text to write back: validated first, then normalized with a
    /// trailing newline, so the settings page never persists a broken file.
    /// </summary>
    public static string NormalizeConfigText(string text)
    {
        var file = ParseConfigText(text);
        var servers = new JsonObject();
        foreach (var (name, server) in file.Servers)
            servers[name] = ToJson(server);

        var root = new JsonObject { ["mcpServers"] = servers };
        if (file.TerminalEnabled)
            root["terminalEnabled"] = true;
        if (file.ToolExposure.Count > 0)
        {
            var overrides = new JsonObject();
            foreach (var (name, mode) in file.ToolExposure)
                overrides[name] = mode;
            root["toolExposure"] = overrides;
        }

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static JsonObject ToJson(KirieMcpServerConfig server)
    {
        if (server.IsHttp)
        {
            var http = new JsonObject { ["url"] = server.Url };
            if (server.Headers is not null)
            {
                var headers = new JsonObject();
                foreach (var (key, value) in server.Headers)
                    headers[key] = value;
                http["headers"] = headers;
            }

            if (!server.Enabled)
                http["enabled"] = false;
            return http;
        }

        var stdio = new JsonObject { ["command"] = server.Command };
        if (server.Args.Count > 0)
        {
            var args = new JsonArray();
            foreach (var argument in server.Args)
                args.Add(argument);
            stdio["args"] = args;
        }

        if (server.Env.Count > 0)
        {
            var env = new JsonObject();
            foreach (var (key, value) in server.Env)
                env[key] = value;
            stdio["env"] = env;
        }

        if (server.Cwd is not null)
            stdio["cwd"] = server.Cwd;
        if (!server.Enabled)
            stdio["enabled"] = false;
        return stdio;
    }
}
