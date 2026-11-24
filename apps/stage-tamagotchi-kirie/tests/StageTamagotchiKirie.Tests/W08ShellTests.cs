using Godot;

internal static class W08ShellTests
{
    public static void RunAll()
    {
        TestsShellWindowBounds();
        TestsShellWindowTrafficLights();
        TestsShellWindowSnapshots();
        TestsScreenMapping();
        TestsShortcutAccelerators();
        TestsShortcutRegistry();
        TestsShortcutPolicyAndKeys();
        TestsPowerMonitorChannels();
        TestsMediaPermissionPolicy();
        TestsSystemPreferences();
        TestsWindowBackdrop();
        TestsSherpawAssets();
        TestsModelAssetStorage();
        TestsModelAssetRepository();
        TestsAppServiceWayland();
    }

    private static void TestsShellWindowBounds()
    {
        // Mirrors Electron's resizeBoundsByDelta example.
        AssertEqual(
            new Rect2I(80, 70, 420, 530),
            KirieShellWindow.ResolveResizedBounds(new Rect2I(100, 100, 400, 500), -20, -30, "nw"),
            "shell resize from the top-left corner");
        AssertEqual(
            new Rect2I(200, 100, 300, 500),
            KirieShellWindow.ResolveResizedBounds(new Rect2I(100, 100, 400, 500), 250, 0, "w"),
            "shell resize stops at the minimum width");
        AssertEqual(
            new Rect2I(100, 100, 500, 500),
            KirieShellWindow.ResolveResizedBounds(new Rect2I(100, 100, 400, 500), 100, 0, "e"),
            "shell resize from the right edge");
        AssertEqual(
            new Rect2I(100, 100, 400, 700),
            KirieShellWindow.ResolveResizedBounds(new Rect2I(100, 100, 400, 500), 0, 200, "s"),
            "shell resize from the bottom edge");
    }

    private static void TestsShellWindowTrafficLights()
    {
        AssertEqual(
            new Vector2I(16, 15),
            KirieShellWindow.ResolveTrafficLightPosition(16, 22.0),
            "traffic lights center on the title bar");
        AssertEqual(
            new Vector2I(16, 0),
            KirieShellWindow.ResolveTrafficLightPosition(16, null),
            "missing center restores the created position");
        AssertEqual<Vector2I?>(
            null,
            KirieShellWindow.ResolveTrafficLightPosition(null, null),
            "no created position restores to nothing");
        AssertEqual(
            KirieAlwaysOnTop.ScreenSaver,
            KirieShellWindow.ResolveAlwaysOnTopLevel(true, isMacOS: true, isWindows: false),
            "macOS pins at the screen-saver level");
        AssertEqual(
            KirieAlwaysOnTop.Standard,
            KirieShellWindow.ResolveAlwaysOnTopLevel(true, isMacOS: false, isWindows: false),
            "Linux pins with standard always-on-top");
        AssertEqual(
            KirieAlwaysOnTop.Off,
            KirieShellWindow.ResolveAlwaysOnTopLevel(false, isMacOS: true, isWindows: true),
            "unpin clears the level");
    }

    private static void TestsShellWindowSnapshots()
    {
        var lifecycle = KirieShellWindow.ResolveLifecycleState(true, false, true, "focus", 42);
        AssertEqual(true, lifecycle.Focused, "lifecycle focus");
        AssertEqual("focus", lifecycle.Reason, "lifecycle reason");

        try
        {
            KirieShellWindow.ResolveLifecycleState(false, false, false, "zoom", 0);
            throw new InvalidOperationException("Expected an unknown lifecycle reason to throw.");
        }
        catch (ArgumentException)
        {
        }

        var controls = KirieShellWindow.ResolveControlsState(
            isMacOS: false, isLinux: true, fullscreen: false,
            maximized: false, minimizable: false, maximizable: false, closable: true);
        AssertEqual(true, controls.Minimizable, "Linux always reports minimizable");
        AssertEqual(true, controls.Maximizable, "Linux always reports maximizable");
        AssertEqual(false, controls.SystemControls, "system controls only on macOS");
    }

    private static void TestsScreenMapping()
    {
        AssertEqual(
            true,
            KirieScreenMapping.ShouldEmitCursorPoint(null, new KirieScreenPoint(1, 2)),
            "first cursor poll sends");
        AssertEqual(
            false,
            KirieScreenMapping.ShouldEmitCursorPoint(new KirieScreenPoint(1, 2), new KirieScreenPoint(1, 2)),
            "unmoved cursor sends nothing");
        AssertEqual(
            true,
            KirieScreenMapping.ShouldEmitCursorPoint(new KirieScreenPoint(1, 2), new KirieScreenPoint(3, 2)),
            "moved cursor sends");

        AssertEqual(
            new KirieScreenPoint(200, 100),
            KirieScreenMapping.DipToScreenPoint(new KirieScreenPoint(100, 50), 2.0f),
            "dip to screen point scales");
        AssertEqual(
            new KirieScreenPoint(100, 50),
            KirieScreenMapping.ScreenToDipPoint(new KirieScreenPoint(200, 100), 2.0f),
            "screen to dip point unscales");
        AssertEqual(
            new KirieScreenRect(200, 100, 400, 200),
            KirieScreenMapping.DipToScreenRect(new KirieScreenRect(100, 50, 200, 100), 2.0f),
            "dip to screen rect scales");
        AssertEqual(
            new KirieScreenRect(100, 50, 200, 100),
            KirieScreenMapping.ScreenToDipRect(new KirieScreenRect(200, 100, 400, 200), 2.0f),
            "screen to dip rect unscales");
    }

    private static void TestsShortcutAccelerators()
    {
        var parsed = KirieShortcutAccelerators.Parse(" CmdOrCtrl + Shift + K ");
        AssertEqual("KeyK", parsed.Key, "accelerator key canonicalizes");
        AssertEqual(
            "CmdOrCtrl+Shift+K",
            KirieShortcutAccelerators.FormatElectronAccelerator(parsed),
            "accelerator formats for Electron");

        AssertEqual(
            true,
            KirieShortcutAccelerators.IsSameKeyCombination(
                new KirieShortcutAccelerator(["cmd-or-ctrl", "shift"], "KeyK"),
                new KirieShortcutAccelerator(["shift", "ctrl"], "KeyK"),
                isMacOS: false),
            "cmd-or-ctrl matches ctrl off macOS");
        AssertEqual(
            false,
            KirieShortcutAccelerators.IsSameKeyCombination(
                new KirieShortcutAccelerator(["cmd-or-ctrl", "shift"], "KeyK"),
                new KirieShortcutAccelerator(["shift", "ctrl"], "KeyK"),
                isMacOS: true),
            "cmd-or-ctrl matches meta on macOS");
        AssertEqual(
            true,
            KirieShortcutAccelerators.IsValid("Mod+Shift+K"),
            "canonical accelerator validates");

        try
        {
            KirieShortcutAccelerators.Parse("Ctrl+Ctrl+K");
            throw new InvalidOperationException("Expected a duplicate modifier to throw.");
        }
        catch (ArgumentException)
        {
        }
    }

    private static KirieShortcutBinding ExampleBinding(string id, string key = "KeyK", bool keyUps = false)
    {
        return new KirieShortcutBinding(
            id,
            new KirieShortcutAccelerator(["cmd-or-ctrl", "shift"], key),
            "global",
            keyUps);
    }

    private static void TestsShortcutRegistry()
    {
        var registry = new KirieGlobalShortcutRegistry();
        var first = registry.Register("window-a", ExampleBinding("one"), isMacOS: false);
        AssertEqual(true, first.Ok, "first registration succeeds");

        var duplicate = registry.Register("window-a", ExampleBinding("one"), isMacOS: false);
        AssertEqual(KirieShortcutFailureReasons.DuplicateId, duplicate.Reason, "duplicate id refuses");

        // The uiohook driver does not consume key events, so a hold binding
        // and an Electron binding on one combination would both fire.
        var conflict = registry.Register(
            "window-b",
            new KirieShortcutBinding(
                "two",
                new KirieShortcutAccelerator(["ctrl", "shift"], "KeyK"),
                "global",
                ReceiveKeyUps: true),
            isMacOS: false);
        AssertEqual(KirieShortcutFailureReasons.Conflict, conflict.Reason, "cross-driver combination conflicts");

        AssertEqual(true, registry.Unregister("one"), "renderer binding unregisters");
        AssertEqual(false, registry.Unregister("missing"), "missing binding unregisters to false");

        var main = registry.RegisterMain(ExampleBinding("spotlight"), isMacOS: false);
        AssertEqual(true, main.Ok, "main shortcut registers");
        AssertEqual(false, registry.Unregister("spotlight"), "renderer reset keeps main shortcuts");
        registry.UnregisterAll();
        AssertEqual(1, registry.List().Count, "renderer reset drops only renderer bindings");

        registry.Register("window-b", ExampleBinding("temp", "KeyJ"), isMacOS: false);
        registry.ReleaseOwner("window-b");
        AssertEqual(1, registry.List().Count, "closed window releases its bindings");
    }

    private static void TestsShortcutPolicyAndKeys()
    {
        var press = new KirieGlobalShortcutService(0);
        AssertEqual(true, press is not null, "shortcut service constructs without a driver");
        press.Dispose();

        AssertEqual(
            KirieShortcutFailureReasons.Unsupported,
            KirieGlobalShortcutPolicy.RefusalReason(
                ExampleBinding("wayland"), keyUpDriverAvailable: true,
                isLinux: true, sessionType: "wayland",
                isMacOS: false, macAccessibilityTrusted: true),
            "native Wayland refuses");
        AssertEqual(
            KirieShortcutFailureReasons.Denied,
            KirieGlobalShortcutPolicy.RefusalReason(
                ExampleBinding("mac"), keyUpDriverAvailable: true,
                isLinux: false, sessionType: null,
                isMacOS: true, macAccessibilityTrusted: false),
            "macOS without trust denies");
        AssertEqual(
            KirieShortcutFailureReasons.Unsupported,
            KirieGlobalShortcutPolicy.RefusalReason(
                ExampleBinding("hold", keyUps: true), keyUpDriverAvailable: false,
                isLinux: false, sessionType: null,
                isMacOS: false, macAccessibilityTrusted: true),
            "key-up binding needs the hook driver");
        AssertEqual(
            null,
            KirieGlobalShortcutPolicy.RefusalReason(
                ExampleBinding("ok"), keyUpDriverAvailable: false,
                isLinux: false, sessionType: null,
                isMacOS: false, macAccessibilityTrusted: true),
            "press binding passes the gates");

        AssertEqual(true, KirieWindowsHotKeyDriver.TryResolveKey("KeyK", out var k), "letter resolves");
        AssertEqual((uint)'K', k, "letter virtual key");
        AssertEqual(true, KirieWindowsHotKeyDriver.TryResolveKey("Digit1", out _), "digit resolves");
        AssertEqual(true, KirieWindowsHotKeyDriver.TryResolveKey("F12", out _), "function key resolves");
        AssertEqual(false, KirieWindowsHotKeyDriver.TryResolveKey("Nope", out _), "unknown key refuses");

        var tracker = new KirieKeyPressTracker();
        AssertEqual(true, tracker.Press("hold"), "first key-down starts a press");
        AssertEqual(false, tracker.Press("hold"), "auto-repeat suppresses");
        AssertEqual(true, tracker.Release("hold"), "key-up completes the press");
        AssertEqual(false, tracker.Release("hold"), "second key-up completes nothing");
    }

    private static void TestsPowerMonitorChannels()
    {
        AssertEqual(
            KiriePowerMonitorEvents.Suspended,
            KiriePowerMonitor.ChannelOf(KiriePowerReason.Suspend),
            "suspend channel");
        AssertEqual(
            KiriePowerMonitorEvents.Resumed,
            KiriePowerMonitor.ChannelOf(KiriePowerReason.Resume),
            "resume channel");
        AssertEqual(
            KiriePowerMonitorEvents.LockScreen,
            KiriePowerMonitor.ChannelOf(KiriePowerReason.SessionLocked),
            "lock channel");
        AssertEqual(
            KiriePowerMonitorEvents.UnlockScreen,
            KiriePowerMonitor.ChannelOf(KiriePowerReason.SessionUnlocked),
            "unlock channel");
    }

    private static void TestsMediaPermissionPolicy()
    {
        AssertEqual(true, KirieMediaPermissionPolicy.IsLocalAppUrl("file:///app/index.html"), "file URL is local");
        AssertEqual(true, KirieMediaPermissionPolicy.IsLocalAppUrl("http://127.0.0.1:5173/"), "loopback is local");
        AssertEqual(true, KirieMediaPermissionPolicy.IsLocalAppUrl("res://src-web/dist/index.html"), "bundled origin is local");
        AssertEqual(false, KirieMediaPermissionPolicy.IsLocalAppUrl("https://example.com/"), "remote URL is not local");

        AssertEqual(
            true,
            KirieMediaPermissionPolicy.ShouldGrantElectronPermission(
                "file:///app/index.html", "media", null, [], ["audio"], null),
            "audio-only local request grants");
        AssertEqual(
            false,
            KirieMediaPermissionPolicy.ShouldGrantElectronPermission(
                "file:///app/index.html", "media", null, [], [], null,
                isDesktopCaptureAuthorized: () => false),
            "unauthorized desktop capture denies");
        AssertEqual(
            true,
            KirieMediaPermissionPolicy.ShouldGrantElectronPermission(
                "file:///app/index.html", "media", null, [], [], null,
                isDesktopCaptureAuthorized: () => true),
            "authorized desktop capture grants");
        AssertEqual(
            false,
            KirieMediaPermissionPolicy.ShouldGrantElectronPermission(
                "https://example.com/", "media", null, [], ["audio"], null),
            "remote audio denies");
        AssertEqual(
            false,
            KirieMediaPermissionPolicy.ShouldGrantElectronPermission(
                "file:///app/index.html", "camera", null, [], null, null),
            "unreviewed category denies");

        var gamepad = new[] { new KirieHidCollection(0x01, 0x05) };
        AssertEqual(
            true,
            KirieMediaPermissionPolicy.ShouldGrantDevicePermission("hid", "file:///app/index.html", gamepad),
            "local gamepad grants");
        AssertEqual(
            false,
            KirieMediaPermissionPolicy.ShouldGrantDevicePermission(
                "hid", "file:///app/index.html", [new KirieHidCollection(0x01, 0x06)]),
            "keyboard collection denies");
        AssertEqual(
            false,
            KirieMediaPermissionPolicy.ShouldGrantDevicePermission("hid", "https://example.com/", gamepad),
            "remote origin denies");
    }

    private static void TestsSystemPreferences()
    {
        AssertEqual(
            "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone",
            KirieSystemPreferences.ResolvePrivacySettingsUrl(isMacOS: true, isWindows: false, "microphone"),
            "macOS microphone pane");
        AssertEqual(
            "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture",
            KirieSystemPreferences.ResolvePrivacySettingsUrl(isMacOS: true, isWindows: false, "screen"),
            "macOS screen pane");
        AssertEqual(
            "ms-settings:privacy-microphone",
            KirieSystemPreferences.ResolvePrivacySettingsUrl(isMacOS: false, isWindows: true, "microphone"),
            "Windows microphone pane");
        AssertEqual<string?>(
            null,
            KirieSystemPreferences.ResolvePrivacySettingsUrl(isMacOS: false, isWindows: true, "screen"),
            "Windows has no screen pane");
        AssertEqual<string?>(
            null,
            KirieSystemPreferences.ResolvePrivacySettingsUrl(isMacOS: false, isWindows: false, "microphone"),
            "Linux has no privacy panes");

        AssertEqual(
            KirieSystemPreferences.StatusNotDetermined,
            KirieSystemPreferences.GetMediaAccessStatus(isLinux: true, "microphone"),
            "Linux media status stays not-determined");
        AssertEqual(
            true,
            KirieSystemPreferences.IsTrustedAccessibilityClient(isMacOS: false, prompt: false),
            "only macOS gates on Accessibility");
    }

    private static KirieWindowBackdropUpdatePayload BackdropPayload()
    {
        return new KirieWindowBackdropUpdatePayload(
        [
            new KirieBackdropRegion(
                "stage", 0, 0, 400, 300, 24, 0.9,
                [new KirieBackdropClip(8, 8, 100, 60, 12)]),
        ]);
    }

    private static void TestsWindowBackdrop()
    {
        var regions = KirieWindowBackdropPolicy.Validate(BackdropPayload());
        AssertEqual(1, regions.Length, "valid regions validate");

        var scaled = KirieWindowBackdropPolicy.ScaleRegion(regions[0], 2.0);
        AssertEqual(800.0, scaled.Width, "zoom scales regions");
        AssertEqual(16.0, scaled.Clips[0].X, "zoom scales clips");

        using var session = new KirieWindowBackdropSession();
        AssertEqual(
            "unsupported",
            session.Update(BackdropPayload(), 1.0, isMacOS: false).State,
            "non-macOS keeps CSS surfaces");
        session.Fail("native bridge went away");
        AssertEqual(
            "unsupported",
            session.Update(BackdropPayload(), 1.0, isMacOS: false).State,
            "unsupported answers even after a latch");

        try
        {
            KirieWindowBackdropPolicy.Validate(new KirieWindowBackdropUpdatePayload(
            [
                new KirieBackdropRegion("dup", 0, 0, 10, 10, 0, 1.0, []),
                new KirieBackdropRegion("dup", 0, 0, 10, 10, 0, 1.0, []),
            ]));
            throw new InvalidOperationException("Expected duplicate region IDs to throw.");
        }
        catch (ArgumentException)
        {
        }

        try
        {
            session.Close();
            session.Update(BackdropPayload(), 1.0, isMacOS: true);
            throw new InvalidOperationException("Expected a closed session to throw.");
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void TestsSherpawAssets()
    {
        AssertEqual(true, KirieSherpawAssets.IsBundledAssetPath("/preload-abc123.data"), "bundled data asset");
        AssertEqual(true, KirieSherpawAssets.IsBundledAssetPath("/preload.js-abc.metadata"), "bundled metadata asset");
        AssertEqual(false, KirieSherpawAssets.IsBundledAssetPath("/../main/index.js"), "traversal rejects");
        AssertEqual(false, KirieSherpawAssets.IsBundledAssetPath("/preload-abc123.data/"), "directory rejects");

        AssertEqual(
            true,
            KirieSherpawAssets.IsServableBundledUrl("airi-sherpaw://assets/preload-abc123.data"),
            "bundled URL serves");
        AssertEqual(
            "/app/out/renderer/assets/preload-abc123.data".Replace('/', Path.DirectorySeparatorChar),
            KirieSherpawAssets.ResolveBundledAssetFile("/app/out/renderer", "airi-sherpaw://assets/preload-abc123.data"),
            "bundled URL resolves under the renderer directory");
        AssertEqual<string?>(
            null,
            KirieSherpawAssets.ResolveBundledAssetFile("/app/out/renderer", "airi-sherpaw://assets/../main/index.js"),
            "traversal URL resolves to nothing");

        var parsed = KirieSherpawAssets.ParseModelUrl("airi-model://assets/speech/v1/data");
        AssertEqual("speech", parsed?.Id, "model URL id");
        AssertEqual("v1", parsed?.Revision, "model URL revision");
        AssertEqual("data", parsed?.File, "model URL file");
        AssertEqual<(string, string, string)?>(
            null,
            KirieSherpawAssets.ParseModelUrl("airi-model://assets/speech/v1/data/extra"),
            "extra segments reject");

        var catalog = new[]
        {
            new KirieModelAssetEntry(
                "speech", "v1", "remote",
                [new KirieModelAssetFile("data", "https://example.test/data")]),
        };
        AssertEqual(true, KirieSherpawAssets.IsServedModelFile(catalog, "speech", "v1", "data"), "catalog serves the file");
        AssertEqual(false, KirieSherpawAssets.IsServedModelFile(catalog, "speech", "v2", "data"), "old revision misses");

        try
        {
            KirieSherpawAssets.ValidateCatalog(
            [
                new KirieModelAssetEntry("dup", "v1", "remote", [new KirieModelAssetFile("data", "https://example.test/a")]),
                new KirieModelAssetEntry("dup", "v1", "remote", [new KirieModelAssetFile("data", "https://example.test/b")]),
            ]);
            throw new InvalidOperationException("Expected duplicate model IDs to throw.");
        }
        catch (ArgumentException)
        {
        }
    }

    private sealed class FakeModelAssetFetcher : IKirieModelAssetFetcher
    {
        private readonly Func<string, KirieModelAssetFileResponse> _respond;

        public FakeModelAssetFetcher(Func<string, KirieModelAssetFileResponse> respond)
        {
            _respond = respond;
        }

        public static KirieModelAssetFileResponse Text(string text, int status = 200)
        {
            return new KirieModelAssetFileResponse(
                status,
                text.Length,
                new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
        }

        public Task<KirieModelAssetFileResponse> FetchAsync(string url, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_respond(url));
        }
    }

    private static KirieModelAssetEntry ExampleModel()
    {
        return new KirieModelAssetEntry(
            "speech", "v1", "remote",
            [
                new KirieModelAssetFile("data", "https://example.test/data"),
                new KirieModelAssetFile("metadata", "https://example.test/metadata"),
            ]);
    }

    private static void TestsModelAssetStorage()
    {
        var home = Path.Combine(Path.GetTempPath(), $"w08-models-{Guid.NewGuid():N}");
        try
        {
            var store = new KirieModelAssetStorage(
                home,
                new FakeModelAssetFetcher(url => FakeModelAssetFetcher.Text($"body of {url}")));
            var model = ExampleModel();
            var progress = new List<(string File, long Loaded, long? Total)>();

            store.InstallAsync(model, (file, loaded, total) => progress.Add((file, loaded, total)))
                .GetAwaiter().GetResult();
            AssertEqual(true, store.HasAsync(model).GetAwaiter().GetResult(), "installed pair reads back");
            AssertEqual(true, progress.Count > 0, "install reports progress");

            store.RemoveAsync(model).GetAwaiter().GetResult();
            AssertEqual(false, store.HasAsync(model).GetAwaiter().GetResult(), "removed pair reads as missing");

            // An empty transfer never publishes a pair.
            var empty = new KirieModelAssetStorage(
                Path.Combine(home, "empty"),
                new FakeModelAssetFetcher(_ => FakeModelAssetFetcher.Text(string.Empty)));
            try
            {
                empty.InstallAsync(model, (_, _, _) => { }).GetAwaiter().GetResult();
                throw new InvalidOperationException("Expected an empty transfer to throw.");
            }
            catch (KirieModelAssetDownloadException error)
            {
                AssertEqual(KirieModelAssetFailureReasons.Incomplete, error.Reason, "empty transfer is incomplete");
            }

            // A host error surfaces its status.
            var failing = new KirieModelAssetStorage(
                Path.Combine(home, "failing"),
                new FakeModelAssetFetcher(_ => FakeModelAssetFetcher.Text("down", 503)));
            try
            {
                failing.InstallAsync(model, (_, _, _) => { }).GetAwaiter().GetResult();
                throw new InvalidOperationException("Expected a host error to throw.");
            }
            catch (KirieModelAssetDownloadException error)
            {
                AssertEqual(KirieModelAssetFailureReasons.Server, error.Reason, "host error is a server failure");
                AssertEqual(503, error.Status, "host error keeps its status");
            }

            // A connection that breaks mid-transfer reports a network failure.
            var breaking = new KirieModelAssetStorage(
                Path.Combine(home, "breaking"),
                new BreakingModelAssetFetcher());
            try
            {
                breaking.InstallAsync(model, (_, _, _) => { }).GetAwaiter().GetResult();
                throw new InvalidOperationException("Expected a broken transfer to throw.");
            }
            catch (KirieModelAssetDownloadException error)
            {
                AssertEqual(KirieModelAssetFailureReasons.Network, error.Reason, "broken transfer is a network failure");
            }

            store.ClearAsync().GetAwaiter().GetResult();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private sealed class BreakingModelAssetFetcher : IKirieModelAssetFetcher
    {
        public Task<KirieModelAssetFileResponse> FetchAsync(string url, CancellationToken cancellationToken)
        {
            return Task.FromResult(new KirieModelAssetFileResponse(200, 4, new BreakingStream()));
        }

        private sealed class BreakingStream : MemoryStream
        {
            public BreakingStream()
                : base(new byte[] { 1, 2, 3, 4 })
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                throw new IOException("connection reset");
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                throw new IOException("connection reset");
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                throw new IOException("connection reset");
            }
        }
    }

    private static void TestsModelAssetRepository()
    {
        var home = Path.Combine(Path.GetTempPath(), $"w08-repo-{Guid.NewGuid():N}");
        try
        {
            var fetcher = new FakeModelAssetFetcher(url => FakeModelAssetFetcher.Text($"body of {url}"));
            using var repository = new KirieModelAssetRepository(
                [ExampleModel(), new KirieModelAssetEntry("bundled-voice", "v1", "bundled",
                    [new KirieModelAssetFile("data", "https://example.test/bundled")])],
                new KirieModelAssetStorage(home, fetcher));
            var seen = new List<KirieModelAssetStatusPayload>();
            using var _ = repository.Subscribe(seen.Add);

            var inspected = repository.InspectAsync("speech").GetAwaiter().GetResult();
            AssertEqual("missing", inspected.State, "uninstalled model inspects as missing");

            // Bundled models need no download.
            repository.EnsureAvailableAsync("bundled-voice").GetAwaiter().GetResult();
            AssertEqual(true, seen.Count == 0, "bundled ensure downloads nothing");

            repository.EnsureAvailableAsync("speech").GetAwaiter().GetResult();
            AssertEqual(
                "installed",
                repository.InspectAsync("speech").GetAwaiter().GetResult().State,
                "ensured model inspects as installed");
            AssertEqual(true, seen.Exists(status => status.State == "installed"), "install broadcasts");

            AssertEqual(false, repository.Cancel("speech"), "idle cancel reports nothing to stop");

            try
            {
                repository.RemoveAsync("bundled-voice").GetAwaiter().GetResult();
                throw new InvalidOperationException("Expected bundled removal to throw.");
            }
            catch (InvalidOperationException)
            {
            }

            repository.RemoveAsync("speech").GetAwaiter().GetResult();
            AssertEqual(
                "missing",
                repository.InspectAsync("speech").GetAwaiter().GetResult().State,
                "removed model inspects as missing");

            try
            {
                repository.EnsureAvailableAsync("nope").GetAwaiter().GetResult();
                throw new InvalidOperationException("Expected an unknown model to throw.");
            }
            catch (ArgumentException)
            {
            }
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static void TestsAppServiceWayland()
    {
        AssertEqual(true, KirieAppService.ResolveIsWayland("wayland", null, null, null), "explicit wayland wins");
        AssertEqual(false, KirieAppService.ResolveIsWayland("x11", null, "wayland", null), "explicit platform wins over env");
        AssertEqual(true, KirieAppService.ResolveIsWayland("auto", null, null, "wayland"), "auto falls through to the session");
        AssertEqual(true, KirieAppService.ResolveIsWayland(null, "wayland", null, null), "ozone hint selects wayland");
        AssertEqual(true, KirieAppService.ResolveIsWayland(null, null, ":0", null), "wayland display selects wayland");
        AssertEqual(false, KirieAppService.ResolveIsWayland(null, null, null, "x11"), "x11 session is not wayland");
        AssertEqual(false, KirieAppService.ResolveIsWayland(null, null, null, null), "no session is not wayland");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"W08 assertion failed ({message}): expected <{expected}>, got <{actual}>.");
        }
    }
}
