/// <summary>
/// Inspector options for the host's remote debugging endpoint.
///
/// Port of the option parsing in Electron's <c>src/main/app/debugger.ts</c>
/// (<c>setupDebugger</c> / <c>openDebugger</c>). The engine half — appending
/// the command-line switch before the app is ready, fetching the target
/// list, and opening the system browser — stays in <c>Main</c> (see the
/// wiring snippet in <c>kirie-host-bootstrap.cs</c>); this file holds the
/// parts that can run without the engine: reading the environment, checking
/// the port, and building the inspector URL from the first target's
/// <c>webSocketDebuggerUrl</c>.
/// </summary>
internal sealed record KirieRemoteDebugOptions(bool Enabled, int Port, bool NoOpen);

internal static class KirieRemoteDebugger
{
    public const string EnabledVariable = "APP_REMOTE_DEBUG";
    public const string PortVariable = "APP_REMOTE_DEBUG_PORT";
    public const string NoOpenVariable = "APP_REMOTE_DEBUG_NO_OPEN";

    /// <summary>Port used when <c>APP_REMOTE_DEBUG_PORT</c> is unset.</summary>
    public const int DefaultPort = 9222;

    /// <summary>
    /// Reads the remote-debug options from the environment. A flag counts as
    /// set only when it is exactly <c>true</c> (any casing), matching
    /// Electron's <c>/^true$/i</c> check.
    /// </summary>
    public static KirieRemoteDebugOptions ReadOptions(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        return new KirieRemoteDebugOptions(
            IsEnabledValue(getEnvironmentVariable(EnabledVariable)),
            ParsePort(getEnvironmentVariable(PortVariable)?.Trim()),
            IsEnabledValue(getEnvironmentVariable(NoOpenVariable)));
    }

    /// <summary>
    /// Parses the remote-debug port. Empty means the default; anything that
    /// is not an integer in 0..65535 throws, like Electron's setup does.
    /// </summary>
    public static int ParsePort(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return DefaultPort;
        }

        if (!int.TryParse(text, out var port) || port < 0 || port > 65535)
        {
            throw new InvalidOperationException($"Invalid remote debug port: {text}");
        }

        return port;
    }

    /// <summary>Endpoint the inspector and the target list hang under.</summary>
    public static string DebuggerEndpoint(int port)
    {
        return $"http://localhost:{port}";
    }

    /// <summary>
    /// Picks the first target, like Electron's <c>openDebugger</c> does with
    /// <c>targets[0]</c>. Returns null when the list is empty.
    /// </summary>
    public static string? SelectFirstTargetUrl(IReadOnlyList<string?> webSocketDebuggerUrls)
    {
        ArgumentNullException.ThrowIfNull(webSocketDebuggerUrls);
        return webSocketDebuggerUrls.Count == 0 ? null : webSocketDebuggerUrls[0];
    }

    /// <summary>
    /// Builds the inspector URL from the target's
    /// <c>webSocketDebuggerUrl</c>: strips the leading <c>ws://</c> and hangs
    /// the rest under <c>{endpoint}/devtools/inspector.html?ws=</c>. Returns
    /// null when there is no usable URL, mirroring Electron's warnings for
    /// "no targets found" and "invalid WebSocket URL".
    /// </summary>
    public static string? TryBuildInspectorUrl(string endpoint, string? webSocketDebuggerUrl)
    {
        if (string.IsNullOrEmpty(endpoint)
            || string.IsNullOrEmpty(webSocketDebuggerUrl)
            || !webSocketDebuggerUrl.StartsWith("ws://", StringComparison.Ordinal))
        {
            return null;
        }

        return $"{endpoint}/devtools/inspector.html?ws={webSocketDebuggerUrl.Substring(5)}";
    }

    internal static bool IsEnabledValue(string? value)
    {
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }
}
