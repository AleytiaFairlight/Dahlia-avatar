using System.Diagnostics;
using System.Text;

/// <summary>
/// Underlying execution state of a computer-use command. Mirrors
/// <c>ExecutionState</c>: <c>NotExecuted</c> failed before dispatch,
/// <c>Executed</c> reached the native command, <c>Unknown</c> lost track
/// (spawn failure, kill, or timeout on a mutation).
/// </summary>
internal enum ComputerUseExecutionState
{
    NotExecuted,
    Executed,
    Unknown,
}

/// <summary>
/// Error thrown when computer-use execution fails, preserving execution
/// state and context. Mirrors <c>ComputerUseExecutionError</c>.
/// </summary>
internal sealed class ComputerUseExecutionError : Exception
{
    public ComputerUseExecutionError(string message, ComputerUseExecutionState executionState, IReadOnlyList<string>? argv = null, int? exitCode = null, string? stderr = null, string? rawMessage = null, Exception? cause = null)
        : base(message, cause)
    {
        ExecutionState = executionState;
        Argv = argv;
        ExitCode = exitCode;
        Stderr = stderr;
        RawMessage = rawMessage ?? StripStatePrefix(message);
    }

    public ComputerUseExecutionState ExecutionState { get; }
    public IReadOnlyList<string>? Argv { get; }
    public int? ExitCode { get; }
    public string? Stderr { get; }
    public string RawMessage { get; }

    internal static string StateName(ComputerUseExecutionState state) => state switch
    {
        ComputerUseExecutionState.NotExecuted => "not_executed",
        ComputerUseExecutionState.Executed => "executed",
        ComputerUseExecutionState.Unknown => "unknown",
        _ => "unknown",
    };

    internal static ComputerUseExecutionState ParseState(string? value) => value switch
    {
        "not_executed" => ComputerUseExecutionState.NotExecuted,
        "executed" => ComputerUseExecutionState.Executed,
        "unknown" => ComputerUseExecutionState.Unknown,
        _ => ComputerUseExecutionState.Unknown,
    };

    private static string StripStatePrefix(string message)
    {
        var match = System.Text.RegularExpressions.Regex.Match(message, @"^\[executionState:\s*\w+\]\s*");
        return match.Success ? message[match.Length..] : message;
    }
}

/// <summary>
/// Execution facts recovered across process boundaries. Mirrors
/// <c>extractErrorDetails</c>: missing or invalid execution facts stay
/// <see cref="ComputerUseExecutionState.Unknown"/>.
/// </summary>
internal sealed record ComputerUseErrorFacts(
    ComputerUseExecutionState ExecutionState,
    ComputerUseExecutionState? AuthoritativeState,
    IReadOnlyList<string>? Argv,
    int? ExitCode,
    string? Stderr,
    string? RawMessage);

/// <summary>One AUV invocation result. Mirrors <c>ComputerUseResult</c>.</summary>
internal sealed record ComputerUseResult(
    IReadOnlyList<string> Argv,
    int ExitCode,
    string Output,
    string Stderr,
    ComputerUseExecutionState ExecutionState);

/// <summary>One run request: argv plus the optional approval and correlation. Mirrors <c>ComputerUseRunInput</c>.</summary>
internal sealed record ComputerUseRunInput(
    IReadOnlyList<string> Argv,
    string? ActionId,
    ComputerUseAttribution? Attribution);

/// <summary>
/// Static error helpers shared by the runtime and the service layer.
/// </summary>
internal static class ComputerUseErrors
{
    /// <summary>
    /// Whether an AUV call asks for help. Help prints as text, so the host
    /// runs it without <c>--json</c>. Mirrors
    /// <c>isComputerUseHelpCall</c>.
    /// </summary>
    public static bool IsHelpCall(IReadOnlyList<string> argv)
    {
        return argv.Contains("--help") || argv.Contains("-h") || (argv.Count > 1 && argv[1] == "help");
    }

    /// <summary>Resolves error details across structured boundaries.</summary>
    public static ComputerUseErrorFacts ExtractFacts(Exception? error, IReadOnlyList<string>? fallbackArgv = null)
    {
        if (error is ComputerUseExecutionError executionError)
        {
            return new ComputerUseErrorFacts(
                executionError.ExecutionState,
                executionError.ExecutionState,
                executionError.Argv ?? fallbackArgv,
                executionError.ExitCode,
                executionError.Stderr,
                executionError.RawMessage);
        }

        var message = error?.Message ?? "Computer use execution failed.";
        var match = System.Text.RegularExpressions.Regex.Match(message, @"\[executionState:\s*(\w+)\]");
        var authoritative = match.Success ? ComputerUseExecutionError.ParseState(match.Groups[1].Value) : (ComputerUseExecutionState?)null;
        var raw = match.Success
            ? message[(match.Index + match.Length)..].TrimStart()
            : message;
        return new ComputerUseErrorFacts(authoritative ?? ComputerUseExecutionState.Unknown, authoritative, fallbackArgv, null, null, raw.Length > 0 ? raw : message);
    }
}

/// <summary>
/// One private AUV daemon connection: the launcher credential plus the
/// endpoint URI. The SDK creates a private socket or pipe and requires its
/// launcher token from every local caller.
/// </summary>
internal sealed record ComputerUseDaemonEndpoint(string Credential, string Endpoint);

/// <summary>
/// Owns the private AUV daemon lifetime. The default implementation is
/// unavailable: the private socket and launcher-token pairing are owned by
/// the Electron Node runtime (<c>@auv-js/sdk</c>), which has no Kirie
/// equivalent yet. Inject a native connector to enable dispatch.
/// </summary>
internal interface IComputerUseDaemonConnector
{
    Task<ComputerUseDaemonEndpoint> ConnectAsync(string binaryPath, string storeRoot, CancellationToken cancellationToken);
    Task StopAsync();
}

/// <summary>Fail-closed daemon connector. Native dispatch stays unavailable until a native connector ships.</summary>
internal sealed class UnavailableComputerUseDaemonConnector : IComputerUseDaemonConnector
{
    public Task<ComputerUseDaemonEndpoint> ConnectAsync(string binaryPath, string storeRoot, CancellationToken cancellationToken)
    {
        return Task.FromException<ComputerUseDaemonEndpoint>(new InvalidOperationException(
            "The AUV daemon connector is unavailable on the Kirie host: the private daemon socket and launcher-token pairing are owned by the Electron Node runtime. Native observation and desktop effects stay unavailable until a native connector ships."));
    }

    public Task StopAsync() => Task.CompletedTask;
}

/// <summary>One settled native process call. A nonzero exit still carries the command's output.</summary>
internal sealed record ComputerUseExecResult(int ExitCode, string Stdout, string Stderr);

/// <summary>Thrown when the native process never started (missing binary, access denied).</summary>
internal sealed class ComputerUseSpawnException : Exception
{
    public ComputerUseSpawnException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Thrown when the native process was killed, timed out, or its pipes were
/// destroyed before it settled. Execution may or may not have happened.
/// </summary>
internal sealed class ComputerUseUnknownExecutionException : Exception
{
    public ComputerUseUnknownExecutionException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Runs one authorized AUV command as a native process. The default
/// implementation mirrors the Electron <c>execFileAsync</c> call: the
/// launcher token travels on stdin (never argv), <c>--json</c> and
/// <c>--store-root</c> are appended by the host, and cancellation kills
/// the process tree.
/// </summary>
internal interface IComputerUseExecutor
{
    Task<ComputerUseExecResult> ExecuteAsync(
        string binaryPath,
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string?> environment,
        string credential,
        CancellationToken cancellationToken);
}

/// <summary>Process-based executor. See <see cref="IComputerUseExecutor"/>.</summary>
internal sealed class ComputerUseProcessExecutor : IComputerUseExecutor
{
    public const int TimeoutMs = 120_000;
    public const int MaxBufferBytes = 4 * 1024 * 1024;

    public async Task<ComputerUseExecResult> ExecuteAsync(
        string binaryPath,
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string?> environment,
        string credential,
        CancellationToken cancellationToken)
    {
        Process? child;
        try
        {
            child = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = binaryPath,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                },
            };
            foreach (var argument in argv)
            {
                child.StartInfo.ArgumentList.Add(argument);
            }

            foreach (var (key, value) in environment)
            {
                if (value is null)
                {
                    child.StartInfo.Environment.Remove(key);
                }
                else
                {
                    child.StartInfo.Environment[key] = value;
                }
            }

            child.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            throw new ComputerUseSpawnException($"Failed to spawn process: {error.Message}", error);
        }

        using (child)
        {
            try
            {
                await child.StandardInput.WriteAsync((credential + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
                await child.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // A CLI that exits before it reads stdin must not raise EPIPE as an unhandled error.
            }

            string stdout;
            string stderr;
            try
            {
                using var timeout = new CancellationTokenSource(TimeoutMs);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                var stdoutTask = child.StandardOutput.ReadToEndAsync(linked.Token);
                var stderrTask = child.StandardError.ReadToEndAsync(linked.Token);
                await child.WaitForExitAsync(linked.Token).ConfigureAwait(false);
                stdout = await stdoutTask.ConfigureAwait(false);
                stderr = await stderrTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException error)
            {
                StopTree(child);
                try
                {
                    await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(error.Message, error, cancellationToken);
                }

                throw new ComputerUseUnknownExecutionException($"Command execution timed out after {TimeoutMs / 1000} seconds.", error);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                throw new ComputerUseUnknownExecutionException($"Command execution failed: {error.Message}", error);
            }

            if (Encoding.UTF8.GetByteCount(stdout) + Encoding.UTF8.GetByteCount(stderr) > MaxBufferBytes)
            {
                throw new ComputerUseUnknownExecutionException("Command output exceeded the host buffer.");
            }

            int exitCode;
            try
            {
                exitCode = child.HasExited ? child.ExitCode : 0;
            }
            catch
            {
                throw new ComputerUseUnknownExecutionException("Command process ended without an exit code.");
            }

            return new ComputerUseExecResult(exitCode, stdout, stderr);
        }
    }

    private static void StopTree(Process child)
    {
        try
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            try
            {
                if (!child.HasExited)
                {
                    child.Kill();
                }
            }
            catch
            {
            }
        }
    }
}

/// <summary>Options for <see cref="ComputerUseRuntime"/>.</summary>
internal sealed class ComputerUseRuntimeOptions
{
    /// <summary>Resolves the AUV executable. Called on first dispatch, like the Electron lazy <c>binaryPath</c>.</summary>
    public required Func<string> BinaryPathProvider { get; init; }
    public required string StoreRoot { get; init; }

    /// <summary>Host-owned pending-action store enforcing single-use approval consumption.</summary>
    public ComputerUsePendingActionManager? ActionManager { get; init; }

    /// <summary>
    /// Whether session attribution is required for real desktop commands.
    /// Defaults to true (fail-closed).
    /// </summary>
    public bool RequireAttribution { get; init; } = true;

    /// <summary>Private daemon lifetime. Defaults to the fail-closed connector.</summary>
    public IComputerUseDaemonConnector Daemon { get; init; } = new UnavailableComputerUseDaemonConnector();

    /// <summary>Native process runner. Swappable in tests.</summary>
    public IComputerUseExecutor Executor { get; init; } = new ComputerUseProcessExecutor();

    /// <summary>Optional log sink. Null disables logging (tests).</summary>
    public Action<string>? Logger { get; init; }
}

/// <summary>
/// Owns one private daemon and serializes desktop operations. Port of
/// Electron's <c>createComputerUseRuntime</c> in
/// <c>src/main/services/airi/computer-use/runtime.ts</c>: frozen-argv
/// validation, host-managed flag rejection, classification gating,
/// attribution enforcement, pending-action authorization, single-flight
/// queue, approval consumption at dispatch, settlement, lingering
/// mutation risk, store-root image reads, and disposal.
///
/// Kirie differences:
/// - The Electron <c>WebContents</c> sender id is the host's single local
///   renderer connection id (an <c>int?</c> parameter).
/// - Process management uses <c>System.Diagnostics.Process</c> instead of
///   <c>execFile</c>; stdio-drain and lingering-descendant tracking are
///   approximated by post-exit output reads and kill-on-cancel.
/// - Image WebP conversion needs a native codec the host does not ship;
///   WebP reads fail closed with a clear message.
/// - Node-only helpers (valibot schemas, <c>file-type</c>, AbortSignal.any)
///   are replaced with inline checks, magic-byte sniffing, and linked
///   <c>CancellationTokenSource</c>.
/// </summary>
internal sealed class ComputerUseRuntime : IDisposable
{
    public const long MaxImageBytes = 8 * 1024 * 1024;
    private const int MaxArgvItems = 128;
    private const int MaxArgvItemChars = 16384;

    private readonly ComputerUseRuntimeOptions _options;
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private bool _hasLingeringMutationRisk;

    public ComputerUseRuntime(ComputerUseRuntimeOptions options)
    {
        _options = options;
    }

    /// <summary>
    /// Runs one validated invocation. Gating happens before the queue wait;
    /// a cancelled queue wait never advances the execution queue. Mutating
    /// commands require a consumed approval; consumption commits host
    /// dispatch, not proof of native execution or its effects.
    /// </summary>
    public async Task<ComputerUseResult> RunAsync(ComputerUseRunInput input, int? senderId = null, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> validatedArgv = [];
        AuvCommandClassification classification = new(AuvCommandCategory.Unknown, null, false, "unvalidated");
        ComputerUseAttribution? attribution = null;
        string? actionId = null;

        try
        {
            validatedArgv = FreezeArgv(input.Argv);
            actionId = input.ActionId;
            if (validatedArgv.Any(ComputerUseClassifier.IsManagedFlag))
            {
                throw new ComputerUseExecutionError("Computer use routing and storage are managed by Dahlia.", ComputerUseExecutionState.NotExecuted, validatedArgv);
            }

            classification = ComputerUseClassifier.Classify(validatedArgv);
            if (classification.Category == AuvCommandCategory.Unknown)
            {
                throw new ComputerUseExecutionError($"Use invoke with a desktop command or --help. ({classification.Reason})", ComputerUseExecutionState.NotExecuted, validatedArgv);
            }

            if (input.Attribution is not null)
            {
                attribution = ComputerUseAttributionValidation.Validate(
                    input.Attribution.SessionId, input.Attribution.TurnId, input.Attribution.ToolCallId, senderId);
            }
            else if (!classification.IsHelp && _options.RequireAttribution)
            {
                throw new ComputerUseExecutionError("Invocation attribution is required (missing sessionId).", ComputerUseExecutionState.NotExecuted, validatedArgv);
            }

            if (!classification.IsHelp && _options.RequireAttribution
                && (attribution?.TurnId is null || attribution?.ToolCallId is null))
            {
                throw new ComputerUseExecutionError("Invocation attribution requires the original turn ID and tool-call ID.", ComputerUseExecutionState.NotExecuted, validatedArgv);
            }

            if (classification.Category == AuvCommandCategory.Mutating)
            {
                RequireMutationApproval(actionId, validatedArgv, attribution, classification);
                if (_hasLingeringMutationRisk)
                {
                    throw new ComputerUseExecutionError(
                        $"Mutating desktop operation '{classification.Command ?? "unknown"}' is rejected: previous mutating operation ended with unconfirmed background processes. Restart application before dispatching new mutations.",
                        ComputerUseExecutionState.NotExecuted, validatedArgv);
                }
            }
        }
        catch (ComputerUseExecutionError)
        {
            throw;
        }
        catch (Exception error)
        {
            throw new ComputerUseExecutionError(error.Message, ComputerUseExecutionState.NotExecuted, validatedArgv, cause: error);
        }

        var dispatched = false;
        string? consumedActionId = null;
        Exception? preDispatchError = null;
        try
        {
            await _queue.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error)
        {
            throw new ComputerUseExecutionError(
                error.Message, ComputerUseExecutionState.NotExecuted, validatedArgv, cause: error);
        }

        try
        {
            if (_disposed)
            {
                throw new ComputerUseExecutionError("Computer use has stopped.", ComputerUseExecutionState.NotExecuted, validatedArgv);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (classification.Category == AuvCommandCategory.Mutating && _hasLingeringMutationRisk)
            {
                throw new ComputerUseExecutionError(
                    $"Mutating desktop operation '{classification.Command ?? "unknown"}' is rejected: previous mutating operation ended with unconfirmed background processes. Restart application before dispatching new mutations.",
                    ComputerUseExecutionState.NotExecuted, validatedArgv);
            }

            if (classification.Category == AuvCommandCategory.Mutating
                && _options.ActionManager is not null && actionId is not null && attribution is not null)
            {
                _options.ActionManager.Validate(actionId, validatedArgv, attribution);
            }

            var binaryPath = _options.BinaryPathProvider();
            var endpoint = await _options.Daemon.ConnectAsync(binaryPath, _options.StoreRoot, cancellationToken).ConfigureAwait(false);
            if (_disposed)
            {
                throw new ComputerUseExecutionError("Computer use has stopped.", ComputerUseExecutionState.NotExecuted, validatedArgv);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var command = new List<string>(validatedArgv);
            if (!command.Contains("--json") && !ComputerUseErrors.IsHelpCall(command))
            {
                command.Add("--json");
            }

            command.Add("--store-root");
            command.Add(_options.StoreRoot);
            var args = new List<string> { "--credential-stdin" };
            args.AddRange(command);

            if (classification.Category == AuvCommandCategory.Mutating
                && _options.ActionManager is not null && actionId is not null && attribution is not null)
            {
                _options.ActionManager.Consume(actionId, validatedArgv, attribution);
                consumedActionId = actionId;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string key && entry.Value is string value)
                {
                    environment[key] = value;
                }
            }

            environment["AUV_ENDPOINT"] = endpoint.Endpoint;
            environment.Remove("AUV_CONTEXT");
            dispatched = true;
            ComputerUseExecResult exec;
            try
            {
                exec = await _options.Executor.ExecuteAsync(binaryPath, args, environment, endpoint.Credential, linked.Token).ConfigureAwait(false);
            }
            catch (ComputerUseSpawnException error)
            {
                throw new ComputerUseExecutionError(error.Message, ComputerUseExecutionState.NotExecuted, validatedArgv, cause: error);
            }
            catch (OperationCanceledException error) when (linked.Token.IsCancellationRequested)
            {
                if (classification.Category == AuvCommandCategory.Mutating)
                {
                    _hasLingeringMutationRisk = true;
                }

                var state = dispatched ? ComputerUseExecutionState.Unknown : ComputerUseExecutionState.NotExecuted;
                throw new ComputerUseExecutionError(error.Message, state, validatedArgv, cause: error);
            }
            catch (OperationCanceledException error)
            {
                // The executor stopped without the host signal: execution is unconfirmed.
                if (classification.Category == AuvCommandCategory.Mutating)
                {
                    _hasLingeringMutationRisk = true;
                }

                throw new ComputerUseExecutionError(error.Message, ComputerUseExecutionState.Unknown, validatedArgv, cause: error);
            }
            catch (ComputerUseUnknownExecutionException error)
            {
                if (classification.Category == AuvCommandCategory.Mutating)
                {
                    _hasLingeringMutationRisk = true;
                }

                throw new ComputerUseExecutionError(error.Message, ComputerUseExecutionState.Unknown, validatedArgv, cause: error);
            }

            SettleConsumed(consumedActionId, exec.ExitCode == 0 ? "success" : "failed", ComputerUseExecutionState.Executed, exec.ExitCode, exec.ExitCode == 0 ? null : exec.Stderr);
            var output = exec.Stdout.Trim();
            return new ComputerUseResult(new List<string>(validatedArgv).AsReadOnly(), exec.ExitCode, output, exec.Stderr, ComputerUseExecutionState.Executed);
        }
        catch (Exception error)
        {
            if (consumedActionId is not null && _options.ActionManager?.Get(consumedActionId)?.Settlement is null)
            {
                var facts = ComputerUseErrors.ExtractFacts(error, validatedArgv);
                _options.ActionManager.Settle(consumedActionId, "failed", facts.ExecutionState, (error as ComputerUseExecutionError)?.ExitCode, facts.RawMessage);
            }

            preDispatchError = error;
            throw;
        }
        finally
        {
            _queue.Release();
            if (classification.Category == AuvCommandCategory.Mutating
                && consumedActionId is null && actionId is not null
                && _options.ActionManager?.Get(actionId)?.Status == ComputerUseActionStatus.Approved)
            {
                // A pre-dispatch failure must not leave a reusable approval.
                var reason = preDispatchError is not null
                    ? ComputerUseErrors.ExtractFacts(preDispatchError, validatedArgv).RawMessage
                    : null;
                _options.ActionManager.Cancel(actionId, reason ?? "Computer use failed before dispatch.");
            }
        }
    }

    private void RequireMutationApproval(string? actionId, IReadOnlyList<string> argv, ComputerUseAttribution? attribution, AuvCommandClassification classification)
    {
        if (_options.ActionManager is null)
        {
            throw new ComputerUseExecutionError(
                $"Mutating desktop operation '{classification.Command ?? "unknown"}' is not authorized on this host.",
                ComputerUseExecutionState.NotExecuted, argv);
        }

        if (actionId is null)
        {
            throw new ComputerUseExecutionError(
                $"Mutating desktop operation '{classification.Command ?? "unknown"}' requires an approved action (actionId missing).",
                ComputerUseExecutionState.NotExecuted, argv);
        }

        if (attribution is null)
        {
            throw new ComputerUseExecutionError("Invocation attribution is required (missing sessionId).", ComputerUseExecutionState.NotExecuted, argv);
        }

        _options.ActionManager.Validate(actionId, argv, attribution);
    }

    private void SettleConsumed(string? actionId, string outcome, ComputerUseExecutionState state, int? exitCode, string? error)
    {
        if (actionId is null || _options.ActionManager is null)
        {
            return;
        }

        _options.ActionManager.Settle(actionId, outcome, state, exitCode, error);
    }

    private static IReadOnlyList<string> FreezeArgv(IReadOnlyList<string>? argv)
    {
        if (argv is null || argv.Count < 2 || argv.Count > MaxArgvItems)
        {
            throw new InvalidOperationException("argv must be an array of 2 to 128 strings.");
        }

        var frozen = new List<string>(argv.Count);
        foreach (var item in argv)
        {
            if (string.IsNullOrEmpty(item) || item.Length > MaxArgvItemChars || item.Contains('\0'))
            {
                throw new InvalidOperationException("argv items must be non-empty strings without null bytes.");
            }

            frozen.Add(item);
        }

        return frozen.AsReadOnly();
    }

    /// <summary>
    /// Reads one screenshot from this host's computer-use store as a data
    /// URL. The path must resolve inside the store, be a file under 8 MiB,
    /// and be PNG or JPEG by magic bytes. WebP fails closed: the host
    /// ships no native WebP codec. Mirrors <c>readImage</c>.
    /// </summary>
    public async Task<string> ReadImageAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Only screenshots from this Dahlia computer-use store can be read.");
        }

        await _queue.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var root = Path.GetFullPath(_options.StoreRoot);
            string target;
            try
            {
                target = Path.GetFullPath(path);
            }
            catch
            {
                throw new InvalidOperationException("Only screenshots from this Dahlia computer-use store can be read.");
            }

            if (!IsWithinRoot(root, target))
            {
                throw new InvalidOperationException("Only screenshots from this Dahlia computer-use store can be read.");
            }

            FileInfo info;
            try
            {
                info = new FileInfo(target);
                if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0 || info.Length > MaxImageBytes)
                {
                    throw new InvalidOperationException("Screenshot must be a file smaller than 8 MiB.");
                }
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Screenshot must be a file smaller than 8 MiB. ({error.Message})");
            }

            byte[] data;
            try
            {
                data = await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Screenshot could not be read. ({error.Message})");
            }

            if (data.Length > MaxImageBytes)
            {
                throw new InvalidOperationException("Screenshot must be a file smaller than 8 MiB.");
            }

            var mime = SniffImageMime(data);
            if (mime is "image/png" or "image/jpeg")
            {
                return $"data:{mime};base64,{Convert.ToBase64String(data)}";
            }

            if (mime == "image/webp")
            {
                throw new InvalidOperationException("Screenshot is WebP, and the Kirie host ships no WebP-to-PNG codec. PNG or JPEG captures are required.");
            }

            throw new InvalidOperationException("Screenshot must be PNG, JPEG, or WebP.");
        }
        finally
        {
            _queue.Release();
        }
    }

    private static bool IsWithinRoot(string root, string target)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rooted = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return target.StartsWith(rooted, comparison) && target.Length > rooted.Length;
    }

    private static string? SniffImageMime(byte[] data)
    {
        if (data.Length >= 8
            && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
        {
            return "image/png";
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (data.Length >= 12
            && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
            && data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P')
        {
            return "image/webp";
        }

        return null;
    }

    /// <summary>
    /// Rejects queued calls, aborts active work, and waits for the owned
    /// daemon to exit. Mirrors <c>dispose</c>.
    /// </summary>
    public async Task DisposeAsync()
    {
        _disposed = true;
        try
        {
            _lifetime.Cancel();
        }
        catch
        {
        }

        _options.ActionManager?.InvalidateAll();
        await _queue.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        _queue.Release();
        try
        {
            await _options.Daemon.StopAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
        _queue.Dispose();
        _lifetime.Dispose();
    }

    /// <summary>
    /// Serializes mutations. A lost lifecycle blocks new writes while the
    /// queue still settles its waiting callers. A known block rejects even
    /// while unrelated observations occupy the queue. Mirrors
    /// <c>executeInSlot</c> (the shared Terminal/native admission gate).
    /// </summary>
    public async Task<T> ExecuteInSlotAsync<T>(Func<CancellationToken, Action, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        if (_hasLingeringMutationRisk)
        {
            static Task<T> Reject()
            {
                return Task.FromException<T>(new ComputerUseExecutionError(
                    "Terminal dispatch is blocked by an earlier desktop operation with unconfirmed background processes.",
                    ComputerUseExecutionState.NotExecuted));
            }

            return await Reject().ConfigureAwait(false);
        }

        await _queue.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_hasLingeringMutationRisk)
            {
                throw new ComputerUseExecutionError(
                    "Terminal dispatch is blocked by an earlier desktop operation with unconfirmed background processes.",
                    ComputerUseExecutionState.NotExecuted);
            }

            return await operation(_lifetime.Token, () => _hasLingeringMutationRisk = true).ConfigureAwait(false);
        }
        finally
        {
            _queue.Release();
        }
    }
}
