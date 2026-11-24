/// <summary>
/// Host startup and shutdown orchestration: the parts of Electron's
/// <c>src/main/index.ts</c> that are not a window, service, or config by
/// themselves.
///
/// <list type="bullet">
/// <item><see cref="KirieLinuxGpuSwitches"/>: the Linux command-line plan
/// (WebGPU enablement, the single joined <c>enable-features</c> value, the
/// Wayland extras, the Vulkan guard, the high-performance GPU request).
/// Godot/CEF reads its own switches; this plan records what Electron
/// passes so the host launcher can pass the same.</item>
/// <item><see cref="KiriePrivilegedSchemes"/>: the custom schemes Electron
/// registers as privileged (<c>airi-model</c>, <c>airi-sherpaw</c>) with
/// standard / secure / fetch / CORS / stream privileges.</item>
/// <item><see cref="KirieUserDataPath"/>: the <c>APP_USER_DATA_PATH</c>
/// override that moves the user-data root before configs and error reports
/// start.</item>
/// <item><see cref="KirieQuitPolicy"/>: the
/// <c>window-all-closed</c> rule (quit everywhere except macOS, where the
/// app stays active until the user quits explicitly).</item>
/// <item><see cref="KirieHostShutdown"/>: the <c>handleAppExit</c> flow —
/// one guarded pass that runs the before-quit hooks and the service stop
/// together, captures per-operation errors like Electron's
/// <c>logIfError</c>, then flushes the file log with further writes held
/// back, returning the process exit code (1 when anything failed).</item>
/// </list>
///
/// WIRING SNIPPET for the coordinator (Main.cs is read-only for this
/// workstream; attach in <c>Main._Ready</c> / <c>_ExitTree</c> /
/// <c>_Notification</c>):
/// <code>
/// // _Ready, first lines (mirrors index.ts top-to-bottom):
/// KirieSystemCertificates.TrustSystemCertificates();
/// var singleInstance = KirieSingleInstanceGuard.TryAcquire(
///     KirieSingleInstanceGuard.DefaultMutexName,
///     () => { /* show the main window: Visible = true; GrabFocus(); */ });
/// if (singleInstance is null) { GetTree().Quit(); return; }
/// var userDataDir = KirieUserDataPath.Resolve(OS.GetEnvironment("APP_USER_DATA_PATH"))
///     ?? OS.GetUserDataDir();
/// var fileLogger = KirieFileLogger.Setup(userDataDir);
/// var remoteDebug = KirieRemoteDebugger.ReadOptions(OS.GetEnvironment);
/// // privileged schemes (airi-model, airi-sherpaw) need the CEF-side
/// // equivalent of protocol.registerSchemesAsPrivileged before any page loads.
/// var globalConfig = KirieAppConfigs.CreateGlobal(() => userDataDir);
/// globalConfig.Setup();
/// var artistryConfig = KirieAppConfigs.CreateArtistry(() => userDataDir);
/// artistryConfig.Setup();
/// // dev windows: if (KirieDevToolsPolicy.ShouldOpenDevTools(OS.IsDebugBuild(), env)) ...
/// // focus: var showMode = KirieWindowFocus.ResolveShowMode(env); ...
/// // shutdown (mirrors handleAppExit + before-quit + window-all-closed):
/// _shutdown = new KirieHostShutdown();
/// KirieLifecycle.OnAppWindowAllClosed(() => { /* per-window cleanup hooks */ });
/// // on all windows closed: await KirieLifecycle.EmitAppWindowAllClosedAsync();
/// //   if (KirieQuitPolicy.ShouldQuitOnWindowsClosed(OS.GetName())) { await ShutdownAndQuit(); }
/// // on quit notification / SIGINT: await ShutdownAndQuit();
/// // private async Task ShutdownAndQuit() {
/// //     var code = await _shutdown.ShutdownAsync(
/// //         KirieLifecycle.EmitAppBeforeQuitAsync, StopServicesAsync,
/// //         () => { fileLogger.Close(); return Task.CompletedTask; },
/// //         (op, error) => DahliaLog.Write($"[app-exit] Failed to {op}: {error}"));
/// //     if (code != 0) { DahliaLog.Write($"shutdown: exiting with code {code}"); }
/// //     GetTree().Quit();
/// // }
/// </code>
/// </summary>
internal sealed record KirieCommandSwitch(string Name, string? Value);

internal static class KirieLinuxGpuSwitches
{
    /// <summary>
    /// Always passed, on every platform: on Windows with hybrid graphics
    /// this asks for the high-performance GPU (the per-app "High
    /// performance" setting); set before the app is ready.
    /// </summary>
    public static KirieCommandSwitch HighPerformanceGpu { get; } = new("force_high_performance_gpu", null);

    /// <summary>
    /// Plans Electron's Linux command-line switches. Mirrors
    /// <c>index.ts</c>: <c>enable-unsafe-webgpu</c> plus one joined
    /// <c>enable-features</c> value (Chromium stores switches by key, so
    /// joining is required — separate appends would overwrite each other).
    /// Wayland sessions add the portal/decoration features and the
    /// <c>ozone-platform-hint=auto</c> default; non-Wayland sessions add
    /// Vulkan instead (Vulkan cannot present on the Wayland Ozone backend).
    /// Empty on non-Linux.
    /// </summary>
    /// <param name="hasOzoneHintSwitch">Whether <c>ozone-platform-hint</c> is already set.</param>
    public static IReadOnlyList<KirieCommandSwitch> Plan(
        bool isLinux,
        string? explicitOzonePlatform,
        string? ozonePlatformHint,
        IReadOnlyDictionary<string, string?>? env,
        bool hasOzoneHintSwitch)
    {
        if (!isLinux)
        {
            return Array.Empty<KirieCommandSwitch>();
        }

        var features = new List<string> { "SharedArrayBuffer" };
        var switches = new List<KirieCommandSwitch>
        {
            new("enable-unsafe-webgpu", null),
        };

        if (KirieOzone.ResolveIsWayland(explicitOzonePlatform, ozonePlatformHint, env))
        {
            features.Add("GlobalShortcutsPortal");
            features.Add("UseOzonePlatform");
            features.Add("WaylandWindowDecorations");
            if (!hasOzoneHintSwitch)
            {
                switches.Add(new KirieCommandSwitch("ozone-platform-hint", "auto"));
            }
        }
        else
        {
            features.Add("Vulkan");
        }

        switches.Add(new KirieCommandSwitch("enable-features", string.Join(',', features)));
        return switches;
    }
}

internal static class KiriePrivilegedSchemes
{
    /// <summary>
    /// Custom schemes Electron registers as privileged before the app is
    /// ready (standard, secure, fetch, CORS, stream). The CEF side needs its
    /// equivalent before any page loads.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } = new[] { "airi-model", "airi-sherpaw" };
}

internal static class KirieUserDataPath
{
    public const string OverrideVariable = "APP_USER_DATA_PATH";

    /// <summary>
    /// Resolves the user-data root override: the trimmed variable, or null
    /// when it is unset or blank (the host default applies).
    /// </summary>
    public static string? Resolve(string? appUserDataPath)
    {
        return string.IsNullOrWhiteSpace(appUserDataPath) ? null : appUserDataPath.Trim();
    }
}

internal static class KirieQuitPolicy
{
    /// <summary>
    /// Mirrors <c>window-all-closed</c>: quit everywhere except on macOS
    /// (<c>darwin</c>), where the app stays active until the user quits
    /// explicitly. <paramref name="platform"/> is <c>OS.GetName()</c> on the
    /// host (<c>macOS</c> for macOS — the coordinator maps it to
    /// <c>darwin</c> at the call site).
    /// </summary>
    public static bool ShouldQuitOnWindowsClosed(string platform)
    {
        return platform != "darwin";
    }
}

internal sealed class KirieHostShutdown
{
    private readonly object _gate = new();
    private bool _exiting;

    /// <summary>Whether a shutdown pass is running or done; further calls are no-ops.</summary>
    public bool IsExiting
    {
        get
        {
            lock (_gate)
            {
                return _exiting;
            }
        }
    }

    /// <summary>
    /// Runs one shutdown pass and returns the process exit code: 0 when
    /// everything stopped and flushed cleanly, 1 when any operation failed.
    /// Mirrors <c>handleAppExit</c>: the before-quit hooks and the service
    /// stop run together with per-operation error capture, then the file log
    /// flushes (the caller holds back further writes first, mirroring
    /// <c>skipFileLogging</c>). Later calls return 0 without doing anything,
    /// mirroring the <c>appExiting</c> guard. Never throws.
    /// </summary>
    public async Task<int> ShutdownAsync(
        Func<Task> emitBeforeQuit,
        Func<Task> stopServices,
        Func<Task> flushLogs,
        Action<string, Exception> logError)
    {
        lock (_gate)
        {
            if (_exiting)
            {
                return 0;
            }

            _exiting = true;
        }

        var failed = false;
        async Task Run(string operation, Func<Task> fn)
        {
            try
            {
                await fn().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failed = true;
                try
                {
                    logError(operation, error);
                }
                catch
                {
                    // Error reporting must not fail the shutdown.
                }
            }
        }

        await Task.WhenAll(
            Run("execute onAppBeforeQuit hooks", emitBeforeQuit),
            Run("stop services", stopServices)).ConfigureAwait(false);
        await Run("flush file logs", flushLogs).ConfigureAwait(false);
        return failed ? 1 : 0;
    }
}
