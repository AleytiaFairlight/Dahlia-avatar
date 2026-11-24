internal static class W01BootstrapTests
{
    public static void RunAll()
    {
        TestsKirieLifecycle();
        TestsKirieFileLogger();
        TestsKirieRemoteDebugger();
        TestsKirieOzone();
        TestsKirieSingleInstance();
        TestsKirieSystemCertificates();
        TestsKiriePersistedConfig();
        TestsKirieAppConfigs();
        TestsKirieDevToolsPolicy();
        TestsKirieWindowFocus();
        TestsKirieRendererLocation();
        TestsKirieLocalUrl();
        TestsKirieReusableWindow();
        TestsKirieHostI18n();
        TestsKirieHostBootstrap();
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"W01 [{message}]: expected <{expected}>, got <{actual}>.");
        }
    }

    private static void TestsKirieLifecycle()
    {
        // Removal detaches the hook; a second removal touches nothing else.
        var hooks = new KirieLifecycleHooks();
        var calls = new List<string>();
        var off = hooks.On(() => { calls.Add("hooked"); return Task.CompletedTask; });
        var offOther = hooks.On(() => { calls.Add("other"); return Task.CompletedTask; });
        off();
        off();
        hooks.EmitAsync().GetAwaiter().GetResult();
        AssertEqual("other", string.Join(',', calls), "removed lifecycle hook stays silent");
        offOther();

        // A hook that removes another hook mid-emit still lets the later hook run.
        var inner = new KirieLifecycleHooks();
        var order = new List<string>();
        Action? offLater = null;
        inner.On(() => { order.Add("first"); offLater?.Invoke(); return Task.CompletedTask; });
        inner.On(() => { offLater?.Invoke(); return Task.CompletedTask; });
        offLater = inner.On(() => { order.Add("later"); return Task.CompletedTask; });
        inner.EmitAsync().GetAwaiter().GetResult();
        AssertEqual("first,later", string.Join(',', order), "emit runs a copy of the hook list");
    }

    private static void TestsKirieFileLogger()
    {
        AssertEqual(
            Path.Combine("logs", "airi-tamagotchi-123.log"),
            KirieFileLogger.CreateLogFilePath("logs", 123),
            "session log file name");

        var dir = Path.Combine(Path.GetTempPath(), $"kirie-file-log-{Guid.NewGuid():N}");
        try
        {
            var handle = KirieFileLogger.SetupAt(dir, 1700000000000);
            AssertEqual(true, handle.HasFile, "session log file created");
            AssertEqual(
                Path.Combine(dir, "logs", "airi-tamagotchi-1700000000000.log"),
                handle.LogFilePath,
                "session log file path");
            handle.AppendLog("hello");
            handle.AppendLog("world\n");
            handle.Close();
            handle.Close();
            var text = File.ReadAllText(handle.LogFilePath!);
            AssertEqual(true, text.Contains("hello\n"), "appended log line");
            AssertEqual(true, text.Contains("world\n"), "newline-terminated log line");
            AssertEqual(false, handle.HasFile, "closed log handle reports no file");
            AssertEqual(true, KirieFileLogger.GetLogFileSize(handle.LogFilePath!) > 0, "log file size");

            KirieFileLoggerHandle.Null.AppendLog("dropped");
            KirieFileLoggerHandle.Null.Close();
            AssertEqual<string?>(null, KirieFileLoggerHandle.Null.LogFilePath, "null handle has no path");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        AssertEqual(null, KirieFileLogger.GetLogFileSize(Path.Combine(Path.GetTempPath(), $"kirie-missing-{Guid.NewGuid():N}.log")), "missing log size reads as missing");
    }

    private static void TestsKirieRemoteDebugger()
    {
        AssertEqual(KirieRemoteDebugger.DefaultPort, KirieRemoteDebugger.ParsePort(null), "default debug port");
        AssertEqual(KirieRemoteDebugger.DefaultPort, KirieRemoteDebugger.ParsePort(string.Empty), "empty debug port");
        try
        {
            KirieRemoteDebugger.ParsePort("banana");
            throw new InvalidOperationException("Expected ParsePort to reject a bad port.");
        }
        catch (InvalidOperationException error)
        {
            AssertEqual(true, error.Message.Contains("banana", StringComparison.Ordinal), "bad debug port message");
        }

        var env = new Dictionary<string, string?> { ["APP_REMOTE_DEBUG"] = "TRUE", ["APP_REMOTE_DEBUG_PORT"] = "9333" };
        var options = KirieRemoteDebugger.ReadOptions(key => env.TryGetValue(key, out var value) ? value : null);
        AssertEqual(true, options.Enabled, "debug flag is case-insensitive");
        AssertEqual(9333, options.Port, "debug port from environment");
        AssertEqual(false, options.NoOpen, "debug no-open defaults off");

        AssertEqual(
            "http://localhost:9333/devtools/inspector.html?ws=abc",
            KirieRemoteDebugger.TryBuildInspectorUrl("http://localhost:9333", "ws://abc"),
            "inspector url from target");
        AssertEqual<string?>(
            null,
            KirieRemoteDebugger.TryBuildInspectorUrl("http://localhost:9333", "wss://abc"),
            "non-ws target builds nothing");
        AssertEqual<string?>(
            null,
            KirieRemoteDebugger.SelectFirstTargetUrl(Array.Empty<string?>()),
            "no targets select nothing");
    }

    private static void TestsKirieOzone()
    {
        // Mirrors the resolveIsWayland cases in Electron's ozone.test.ts.
        AssertEqual(true, KirieOzone.ResolveIsWayland("wayland", null, new Dictionary<string, string?>()), "explicit wayland");
        AssertEqual(
            false,
            KirieOzone.ResolveIsWayland("x11", null, new Dictionary<string, string?> { ["WAYLAND_DISPLAY"] = "wayland-0", ["XDG_SESSION_TYPE"] = "wayland" }),
            "explicit x11 wins over the environment");
        AssertEqual(
            true,
            KirieOzone.ResolveIsWayland("auto", null, new Dictionary<string, string?> { ["WAYLAND_DISPLAY"] = "wayland-0" }),
            "auto falls back to the environment");
        AssertEqual(
            false,
            KirieOzone.ResolveIsWayland("auto", null, new Dictionary<string, string?> { ["XDG_SESSION_TYPE"] = "x11" }),
            "auto without wayland variables");
        AssertEqual(true, KirieOzone.ResolveIsWayland(null, "wayland", new Dictionary<string, string?>()), "platform hint wayland");
        AssertEqual(
            false,
            KirieOzone.ResolveIsWayland(null, "x11", new Dictionary<string, string?> { ["WAYLAND_DISPLAY"] = "wayland-0" }),
            "platform hint x11 wins over the environment");
        AssertEqual(
            false,
            KirieOzone.ResolveIsWayland(null, "auto", new Dictionary<string, string?>()),
            "auto hint without wayland variables");
        AssertEqual(
            true,
            KirieOzone.ResolveIsWayland(null, null, new Dictionary<string, string?> { ["XDG_SESSION_TYPE"] = "wayland" }),
            "session type wayland");
        AssertEqual(false, KirieOzone.ResolveIsWayland(null, null, null), "no environment means no wayland");
    }

    private static void TestsKirieSingleInstance()
    {
        AssertEqual("DahliaKirieSingleInstance", KirieSingleInstanceGuard.DefaultMutexName, "single-instance mutex name");

        // A unique name per run so a running host never interferes with the test.
        var name = $"DahliaKirieSingleInstanceTest-{Guid.NewGuid():N}";
        var focused = 0;
        using var primary = KirieSingleInstanceGuard.TryAcquire(name, () => focused++);
        if (primary is null)
        {
            // Named mutexes are unavailable here; the secondary path is the only safe one.
            AssertEqual(false, OperatingSystem.IsWindows(), "primary lock only missing off Windows");
            return;
        }

        using var secondary = KirieSingleInstanceGuard.TryAcquire(name, () => focused++);
        AssertEqual<KirieSingleInstanceGuard?>(null, secondary, "second host does not start");
        primary.NotifySecondInstance();
        AssertEqual(1, focused, "second launch focuses the main window");
        primary.Dispose();
    }

    private static void TestsKirieSystemCertificates()
    {
        AssertEqual(true, KirieSystemCertificates.TrustSystemCertificates(), "system certificates trusted");
        AssertEqual(true, KirieSystemCertificates.ReadSystemRootCount() >= 0, "system root count never throws");
    }

    private static KiriePersistedConfig<W01TestConfig> CreateW01Config(string dir, Action<string>? onError = null)
    {
        return new KiriePersistedConfig<W01TestConfig>(
            "w01", "options.json",
            () => dir,
            () => new W01TestConfig(),
            raw =>
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<W01TestConfig>(raw);
                if (parsed is null)
                {
                    return ((W01TestConfig?)null, (string?)"empty config");
                }

                return ((W01TestConfig?)parsed, (string?)null);
            },
            value => System.Text.Json.JsonSerializer.Serialize(value),
            onError);
    }

    private static void TestsKiriePersistedConfig()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"kirie-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var errors = new List<string>();
            var config = CreateW01Config(dir, errors.Add);

            var missing = config.Setup();
            AssertEqual(KirieConfigStatus.Missing, missing.Status, "missing config status");
            AssertEqual(0, config.Get()!.Value, "missing config default");
            AssertEqual($"w01-options.json", Path.GetFileName(missing.Path), "config file name");

            config.Update(new W01TestConfig { Value = 7 });
            AssertEqual(7, config.Get()!.Value, "updated config value");
            var reread = CreateW01Config(dir, errors.Add).Setup();
            AssertEqual(KirieConfigStatus.Ok, reread.Status, "reread config status");
            AssertEqual(7, reread.Value!.Value, "saved config round-trips");

            File.WriteAllText(Path.Combine(dir, "w01-options.json"), "{oops");
            var healed = CreateW01Config(dir, errors.Add).Setup();
            AssertEqual(KirieConfigStatus.Invalid, healed.Status, "invalid config status");
            AssertEqual(true, healed.Healed, "invalid config heals");
            AssertEqual(true, File.Exists(Path.Combine(dir, "w01-options.json.bak")), "invalid config backs up");
            AssertEqual(
                KirieConfigStatus.Ok,
                CreateW01Config(dir, errors.Add).Setup().Status,
                "healed config reads back");
            AssertEqual(0, errors.Count, "no save errors on the happy path");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsKirieAppConfigs()
    {
        var (ok, okIssue) = KirieAppConfigs.ParseGlobal("""{"language":"en","updateChannel":"beta"}""");
        AssertEqual<string?>(null, okIssue, "valid global config parses");
        AssertEqual("beta", ok!.UpdateChannel, "global update channel");

        var (_, badChannel) = KirieAppConfigs.ParseGlobal("""{"updateChannel":"nope"}""");
        AssertEqual(true, badChannel is not null, "unknown update channel is invalid");
        var (_, badModifier) = KirieAppConfigs.ParseGlobal(
            """{"spotlightShortcutAccelerator":{"key":"KeyA","modifiers":["nope"]}}""");
        AssertEqual(true, badModifier is not null, "unknown shortcut modifier is invalid");
        var (_, badKey) = KirieAppConfigs.ParseGlobal(
            """{"spotlightShortcutAccelerator":{"key":"","modifiers":[]}}""");
        AssertEqual(true, badKey is not null, "empty shortcut key is invalid");

        var (artistry, artistryIssue) = KirieAppConfigs.ParseArtistry("{}");
        AssertEqual<string?>(null, artistryIssue, "empty artistry object parses");
        AssertEqual("none", artistry!.ArtistryProvider, "artistry default provider");
        AssertEqual("http://localhost:8188", artistry.ArtistryGlobals.ComfyuiServerUrl, "artistry default server");
        AssertEqual(4d, artistry.ArtistryGlobals.ReplicateInferenceSteps, "artistry default steps");

        var (hub, _) = KirieAppConfigs.ParseIOTraceHub("{}");
        AssertEqual(false, hub!.Collecting, "trace hub defaults off");
        var (recording, _) = KirieAppConfigs.ParseIOTraceRecording("{}");
        AssertEqual(false, recording!.Enabled, "trace recording defaults off");

        var dir = Path.Combine(Path.GetTempPath(), $"kirie-app-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var global = KirieAppConfigs.CreateGlobal(() => dir);
            AssertEqual(KirieConfigStatus.Missing, global.Setup().Status, "global setup starts missing");
            global.Update(new KirieGlobalAppConfig(Language: "en", UpdateChannel: "stable"));
            AssertEqual(
                KirieConfigStatus.Ok,
                KirieAppConfigs.CreateGlobal(() => dir).Setup().Status,
                "global setup reads the saved file");
            AssertEqual(
                "app-options.json",
                Path.GetFileName(global.GetDiagnostics()!.Path),
                "global config file name");

            File.WriteAllText(
                Path.Combine(dir, "app-options.json"),
                """{"updateChannel":"nope"}""");
            var invalid = KirieAppConfigs.CreateGlobal(() => dir).Setup();
            AssertEqual(KirieConfigStatus.Invalid, invalid.Status, "bad global config is invalid");
            AssertEqual(true, invalid.Healed, "bad global config heals to the default");
            AssertEqual(
                KirieConfigStatus.Ok,
                KirieAppConfigs.CreateGlobal(() => dir).Setup().Status,
                "healed global config reads back");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsKirieDevToolsPolicy()
    {
        var empty = new Dictionary<string, string?>();
        AssertEqual(false, KirieDevToolsPolicy.ShouldOpenDevTools(false, empty), "release stays shut");
        AssertEqual(true, KirieDevToolsPolicy.ShouldOpenDevTools(true, empty), "dev opens devtools");
        AssertEqual(
            true,
            KirieDevToolsPolicy.ShouldOpenDevTools(false, new Dictionary<string, string?> { ["APP_DEBUG"] = "1" }),
            "app debug opts in");
        AssertEqual(
            true,
            KirieDevToolsPolicy.ShouldOpenDevTools(false, new Dictionary<string, string?> { ["MAIN_APP_DEBUG"] = "yes" }),
            "main debug opts in");
        AssertEqual(
            false,
            KirieDevToolsPolicy.ShouldOpenDevTools(true, new Dictionary<string, string?> { ["APP_DEBUG"] = "0" }),
            "zero opts out over dev mode");
        AssertEqual(
            false,
            KirieDevToolsPolicy.ShouldOpenDevTools(true, new Dictionary<string, string?> { ["MAIN_APP_DEBUG"] = "0", ["APP_DEBUG"] = "1" }),
            "zero wins over the other flag");
    }

    private static void TestsKirieWindowFocus()
    {
        var empty = new Dictionary<string, string?>();
        AssertEqual(false, KirieWindowFocus.IsFocusIgnored(empty), "focus by default");
        AssertEqual(false, KirieWindowFocus.IsFocusIgnored(null), "missing environment keeps focus");
        AssertEqual(
            true,
            KirieWindowFocus.IsFocusIgnored(new Dictionary<string, string?> { ["APP_IGNORE_FOCUS"] = "1" }),
            "ignore flag opts in");
        AssertEqual(
            false,
            KirieWindowFocus.IsFocusIgnored(new Dictionary<string, string?> { ["APP_IGNORE_FOCUS"] = "0" }),
            "zero keeps focus");
        AssertEqual(
            false,
            KirieWindowFocus.IsFocusIgnored(new Dictionary<string, string?> { ["APP_IGNORE_FOCUS"] = "" }),
            "empty keeps focus");
        AssertEqual(KirieWindowShowMode.Show, KirieWindowFocus.ResolveShowMode(empty), "normal show mode");
        AssertEqual(
            KirieWindowShowMode.ShowInactive,
            KirieWindowFocus.ResolveShowMode(new Dictionary<string, string?> { ["APP_IGNORE_FOCUS"] = "yes" }),
            "ignored show mode");
        AssertEqual(false, KirieWindowFocus.ResolveTakesFocus(new Dictionary<string, string?> { ["APP_IGNORE_FOCUS"] = "1" }), "ignored window takes no focus");
    }

    private static void TestsKirieRendererLocation()
    {
        AssertEqual(
            Path.Combine("..", "renderer"),
            Path.GetRelativePath(
                Path.GetFullPath("main"),
                KirieRendererLocation.ResolveRendererRoot(Path.GetFullPath("main"))),
            "renderer root sits beside the main bundle");
        AssertEqual(
            Path.Combine("root", "index.html"),
            KirieRendererLocation.PackagedPageFile("root"),
            "packaged page file");
        AssertEqual(
            "http://localhost:5173/index.html",
            KirieRendererLocation.DevPageUrl("http://localhost:5173/"),
            "dev page url at the server root");
        AssertEqual(
            "http://localhost:5173/app/custom.html",
            KirieRendererLocation.DevPageUrl("http://localhost:5173/app/page", "custom.html"),
            "dev page url swaps the last segment");

        var target = KirieRendererLocation.WithHashRoute(
            "http://localhost:5173/", "/about",
            new Dictionary<string, string> { ["synced-leader"] = "false" });
        AssertEqual(
            "http://localhost:5173/?synced-leader=false#/about",
            target.Url,
            "hash route with query");
        AssertEqual(
            "http://localhost:5173/#/chat",
            KirieRendererLocation.WithHashRoute("http://localhost:5173", "/chat").Url,
            "hash route without query");

        var file = KirieRendererLocation.WithFileHashRoute("index.html", "/notice");
        AssertEqual("index.html", file.FilePath, "file target path");
        AssertEqual("/notice", file.Hash, "file target hash");
    }

    private static void TestsKirieLocalUrl()
    {
        AssertEqual(true, KirieLocalUrl.IsLocalAppUrl("file:///C:/app/index.html", null), "packaged file page is local");
        AssertEqual(true, KirieLocalUrl.IsLocalAppUrl("res://src-web/dist/index.html", null), "packaged res page is local");
        AssertEqual(
            true,
            KirieLocalUrl.IsLocalAppUrl("http://127.0.0.1:5173/#/chat", "http://127.0.0.1:5173/"),
            "dev page on the same origin is local");
        AssertEqual(
            false,
            KirieLocalUrl.IsLocalAppUrl("http://127.0.0.1:5174/#/chat", "http://127.0.0.1:5173/"),
            "dev page on another origin is remote");
        AssertEqual(false, KirieLocalUrl.IsLocalAppUrl("https://example.com/", "http://127.0.0.1:5173/"), "remote page is remote");
        AssertEqual(false, KirieLocalUrl.IsLocalAppUrl(null, null), "missing url is remote");
        AssertEqual(false, KirieLocalUrl.IsLocalAppUrl("not a url", null), "unparsable url is remote");
    }

    private static void TestsKirieReusableWindow()
    {
        // One setup serves every caller; closing without notice keeps the slot.
        var setups = 0;
        var live = true;
        var window = new KirieReusableWindow<string>(
            () => Task.FromResult($"window-{++setups}"),
            _ => live,
            _ => { });
        var first = window.GetWindowAsync().GetAwaiter().GetResult();
        AssertEqual("window-1", first, "first window created");
        AssertEqual(
            true,
            ReferenceEquals(first, window.GetWindowAsync().GetAwaiter().GetResult()),
            "open window is reused");
        AssertEqual("window-1", window.GetOpenWindow(), "peek returns the open window");

        // A creation that a close overtakes discards its window.
        var gate = new TaskCompletionSource<string>();
        var discarded = new List<string>();
        var racing = new KirieReusableWindow<string>(() => gate.Task, _ => true, discarded.Add);
        var pending = racing.GetWindowAsync();
        var alsoPending = racing.GetWindowAsync();
        AssertEqual(true, ReferenceEquals(pending, alsoPending), "concurrent callers share the creation");
        racing.Close();
        gate.SetResult("late");
        try
        {
            pending.GetAwaiter().GetResult();
            throw new InvalidOperationException("Expected the overtook creation to fail.");
        }
        catch (InvalidOperationException error)
        {
            AssertEqual("Window closed during creation", error.Message, "overtake error message");
        }

        AssertEqual("late", string.Join(',', discarded), "overtook window is discarded");
        AssertEqual<string?>(null, racing.GetOpenWindow(), "discarded window leaves no slot");

        // Closing with notice frees the slot for the next window.
        live = false;
        AssertEqual<string?>(null, window.GetOpenWindow(), "dead window peeks as missing");
        var second = window.GetWindowAsync().GetAwaiter().GetResult();
        AssertEqual("window-2", second, "dead window is created again");
        window.NotifyClosed(second);
        AssertEqual<string?>(null, window.GetOpenWindow(), "closed notice clears the slot");
    }

    private static void TestsKirieHostI18n()
    {
        var messages = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en"] = new Dictionary<string, string> { ["tray.show"] = "Show {app}", ["tray.quit"] = "Quit" },
            ["ja"] = new Dictionary<string, string> { ["tray.quit"] = "終了" },
        };
        var i18n = new KirieHostI18n(messages, "ja");
        AssertEqual("終了", i18n.T("tray.quit"), "translated key");
        AssertEqual("Show Dahlia", i18n.T("tray.show", new Dictionary<string, string> { ["app"] = "Dahlia" }), "missing key falls back to english");
        AssertEqual("tray.missing", i18n.T("tray.missing"), "unknown key returns the key");
        i18n.Locale = "en";
        AssertEqual("Quit", i18n.T("tray.quit"), "locale switch");
    }

    private static void TestsKirieHostBootstrap()
    {
        var empty = new Dictionary<string, string?>();
        AssertEqual(0, KirieLinuxGpuSwitches.Plan(false, null, null, empty, false).Count, "no switches off linux");

        var x11 = KirieLinuxGpuSwitches.Plan(true, "x11", null, new Dictionary<string, string?> { ["WAYLAND_DISPLAY"] = "wayland-0" }, false);
        var features = x11.Single(entry => entry.Name == "enable-features").Value;
        AssertEqual("SharedArrayBuffer,Vulkan", features, "non-wayland linux features join in one switch");
        AssertEqual(1, x11.Count(entry => entry.Name == "enable-features"), "features join instead of overwriting");
        AssertEqual(
            "force_high_performance_gpu",
            KirieLinuxGpuSwitches.HighPerformanceGpu.Name,
            "high-performance gpu requested");

        var wayland = KirieLinuxGpuSwitches.Plan(true, null, null, new Dictionary<string, string?> { ["WAYLAND_DISPLAY"] = "wayland-0" }, false);
        AssertEqual(
            "SharedArrayBuffer,GlobalShortcutsPortal,UseOzonePlatform,WaylandWindowDecorations",
            wayland.Single(entry => entry.Name == "enable-features").Value,
            "wayland linux features");
        AssertEqual(
            "auto",
            wayland.Single(entry => entry.Name == "ozone-platform-hint").Value,
            "wayland hint defaults to auto");
        AssertEqual(
            0,
            KirieLinuxGpuSwitches.Plan(true, null, null, new Dictionary<string, string?> { ["WAYLAND_DISPLAY"] = "wayland-0" }, true)
                .Count(entry => entry.Name == "ozone-platform-hint"),
            "existing hint switch is kept");

        AssertEqual(
            "airi-model,airi-sherpaw",
            string.Join(',', KiriePrivilegedSchemes.Names),
            "privileged schemes");
        AssertEqual<string?>(null, KirieUserDataPath.Resolve("   "), "blank user-data override ignored");
        AssertEqual("/data", KirieUserDataPath.Resolve("  /data "), "user-data override trims");
        AssertEqual(false, KirieQuitPolicy.ShouldQuitOnWindowsClosed("darwin"), "macos stays alive");
        AssertEqual(true, KirieQuitPolicy.ShouldQuitOnWindowsClosed("Windows"), "other platforms quit");

        // Clean shutdown exits 0.
        var shutdown = new KirieHostShutdown();
        var code = shutdown.ShutdownAsync(
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            (_, _) => throw new InvalidOperationException("must not log")).GetAwaiter().GetResult();
        AssertEqual(0, code, "clean shutdown exits zero");
        AssertEqual(true, shutdown.IsExiting, "shutdown marks exiting");
        var again = shutdown.ShutdownAsync(
            () => throw new InvalidOperationException("must not rerun"),
            () => throw new InvalidOperationException("must not rerun"),
            () => throw new InvalidOperationException("must not rerun"),
            (_, _) => throw new InvalidOperationException("must not log")).GetAwaiter().GetResult();
        AssertEqual(0, again, "second shutdown is a no-op");

        // A failing hook still lets the stop run, and the exit code marks it.
        var failing = new KirieHostShutdown();
        var ran = new List<string>();
        var failures = new List<string>();
        var badCode = failing.ShutdownAsync(
            () => { ran.Add("hooks"); throw new IOException("hooks broke"); },
            () => { ran.Add("stop"); return Task.CompletedTask; },
            () => { ran.Add("flush"); return Task.CompletedTask; },
            (operation, _) => failures.Add(operation)).GetAwaiter().GetResult();
        AssertEqual(1, badCode, "failed shutdown exits one");
        AssertEqual("hooks,stop,flush", string.Join(',', ran), "shutdown runs everything despite errors");
        AssertEqual("execute onAppBeforeQuit hooks", string.Join(',', failures), "shutdown reports the operation");
    }
}

internal sealed class W01TestConfig
{
    public int Value { get; set; }
}
