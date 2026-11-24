using System.Net.Http;
using System.Text.Json;

internal static class W06PluginsTests
{
    public static void RunAll()
    {
        TestsPluginEventIds();
        TestsHomeAssistantBaseUrl();
        TestsHomeAssistantConfigUpdate();
        TestsHomeAssistantAllowedRequests();
        TestsHomeAssistantRequestUrl();
        TestsHomeAssistantTokenPreview();
        TestsHomeAssistantRequestErrors();
        TestsWidgetAssetRoute();
        TestsMountedAssetPath();
        TestsToolRegistry();
        TestsManagedSessions();
        TestsManifestReader();
        TestsPluginActivation();
        TestsRegistrySnapshot();
        TestsDirectoryImportContainment();
        TestsDirectoryImporterRoundTrip();
        TestsConfigStoreRoundTrip();
        TestsAssetService();
        TestsGameletOrchestration();
        TestsIoTraceHub();
        TestsIoTraceRecording();
    }

    private static void TestsPluginEventIds()
    {
        AssertEqual("eventa:invoke:electron:plugins:list", KiriePluginEvents.PluginList.Tag, "plugin list channel");
        AssertEqual("eventa:invoke:electron:plugins:set-enabled", KiriePluginEvents.PluginSetEnabled.Tag, "plugin set-enabled channel");
        AssertEqual("eventa:invoke:electron:plugins:set-auto-reload", KiriePluginEvents.PluginSetAutoReload.Tag, "plugin set-auto-reload channel");
        AssertEqual("eventa:invoke:electron:plugins:load-enabled", KiriePluginEvents.PluginLoadEnabled.Tag, "plugin load-enabled channel");
        AssertEqual("eventa:invoke:electron:plugins:load", KiriePluginEvents.PluginLoad.Tag, "plugin load channel");
        AssertEqual("eventa:invoke:electron:plugins:unload", KiriePluginEvents.PluginUnload.Tag, "plugin unload channel");
        AssertEqual("eventa:invoke:electron:plugins:inspect", KiriePluginEvents.PluginInspect.Tag, "plugin inspect channel");
        AssertEqual("eventa:invoke:electron:plugins:import-directory:prepare", KiriePluginEvents.PluginPrepareDirectoryImport.Tag, "plugin import prepare channel");
        AssertEqual("eventa:invoke:electron:plugins:import-directory:commit", KiriePluginEvents.PluginCommitDirectoryImport.Tag, "plugin import commit channel");
        AssertEqual("eventa:invoke:electron:plugins:import-directory:cancel", KiriePluginEvents.PluginCancelDirectoryImport.Tag, "plugin import cancel channel");
        AssertEqual("eventa:invoke:electron:plugins:asset-base-url", KiriePluginEvents.PluginGetAssetBaseUrl.Tag, "plugin asset base url channel");
        AssertEqual("eventa:invoke:electron:plugins:tools:list", KiriePluginEvents.PluginListAgentTools.Tag, "plugin agent tools channel");
        AssertEqual("eventa:invoke:electron:plugins:tools:list-xsai", KiriePluginEvents.PluginListXsaiTools.Tag, "plugin xsai tools channel");
        AssertEqual("eventa:invoke:electron:plugins:tools:invoke", KiriePluginEvents.PluginInvokeTool.Tag, "plugin invoke tool channel");
        AssertEqual("eventa:event:electron:plugins:tools:changed", KiriePluginEvents.PluginToolsChanged.Id, "plugin tools changed event");
        AssertEqual("eventa:invoke:electron:plugins:capability:update", KiriePluginEvents.PluginUpdateCapability.Tag, "plugin capability channel");
        AssertEqual("eventa:invoke:home-assistant:get-config", KiriePluginEvents.HomeAssistantGetConfig.Tag, "home assistant get-config channel");
        AssertEqual("eventa:invoke:home-assistant:set-config", KiriePluginEvents.HomeAssistantSetConfig.Tag, "home assistant set-config channel");
        AssertEqual("eventa:invoke:home-assistant:request", KiriePluginEvents.HomeAssistantRequest.Tag, "home assistant request channel");
        AssertEqual("eventa:invoke:electron:io-trace-hub:emit", KiriePluginEvents.IoTraceHubEmit.Tag, "trace hub emit channel");
        AssertEqual("eventa:invoke:electron:io-trace-hub:get", KiriePluginEvents.IoTraceHubGet.Tag, "trace hub get channel");
        AssertEqual("eventa:invoke:electron:io-trace-hub:subscribe", KiriePluginEvents.IoTraceHubSubscribe.Tag, "trace hub subscribe channel");
        AssertEqual("eventa:event:electron:io-trace-hub:feed", KiriePluginEvents.IoTraceHubFeed.Id, "trace hub feed event");
        AssertEqual("eventa:invoke:electron:io-trace-recording:get", KiriePluginEvents.IoTraceRecordingGet.Tag, "trace recording get channel");
        AssertEqual("eventa:invoke:electron:io-trace-recording:set-enabled", KiriePluginEvents.IoTraceRecordingSetEnabled.Tag, "trace recording set-enabled channel");
        AssertEqual("eventa:event:electron:io-trace-recording:changed", KiriePluginEvents.IoTraceRecordingChanged.Id, "trace recording changed event");
    }

    private static void TestsHomeAssistantBaseUrl()
    {
        AssertEqual("http://homeassistant.local:8123", KirieHomeAssistantRules.NormalizeBaseUrl("  http://homeassistant.local:8123/  "), "base url trim");
        AssertEqual("http://homeassistant.local:8123", KirieHomeAssistantRules.NormalizeBaseUrl("http://homeassistant.local:8123///"), "base url slashes");
        AssertEqual(string.Empty, KirieHomeAssistantRules.NormalizeBaseUrl("   "), "empty base url stays empty");
        ExpectThrow(() => KirieHomeAssistantRules.NormalizeBaseUrl("file:///etc/passwd"), "must start with http", "file scheme refused");
        ExpectThrow(() => KirieHomeAssistantRules.NormalizeBaseUrl("homeassistant.local"), "is not a valid URL", "relative url refused");
    }

    private static void TestsHomeAssistantConfigUpdate()
    {
        var stored = new KirieHomeAssistantStoredConfig("http://homeassistant.local:8123", "stored-token");
        AssertEqual(stored, KirieHomeAssistantRules.ResolveConfigUpdate(stored, new HomeAssistantConfigUpdatePayload("http://homeassistant.local:8123", null)), "same address keeps token");
        ExpectThrow(
            () => KirieHomeAssistantRules.ResolveConfigUpdate(stored, new HomeAssistantConfigUpdatePayload("https://attacker.example", null)),
            KirieHomeAssistantRules.RejectionAddressChanged,
            "address move without token refused");
        AssertEqual(
            new KirieHomeAssistantStoredConfig("https://other.example", "new-token"),
            KirieHomeAssistantRules.ResolveConfigUpdate(stored, new HomeAssistantConfigUpdatePayload("https://other.example", "new-token")),
            "new address with token accepted");
        AssertEqual(
            new KirieHomeAssistantStoredConfig("http://homeassistant.local:8123", string.Empty),
            KirieHomeAssistantRules.ResolveConfigUpdate(stored, new HomeAssistantConfigUpdatePayload("http://homeassistant.local:8123", "")),
            "empty token clears the secret");
        AssertEqual(
            new KirieHomeAssistantStoredConfig(string.Empty, string.Empty),
            KirieHomeAssistantRules.ResolveConfigUpdate(stored, new HomeAssistantConfigUpdatePayload("   ", null)),
            "empty address clears both");
        ExpectThrow(
            () => KirieHomeAssistantRules.ResolveConfigUpdate(
                new KirieHomeAssistantStoredConfig(string.Empty, string.Empty),
                new HomeAssistantConfigUpdatePayload("http://homeassistant.local:8123", null)),
            KirieHomeAssistantRules.RejectionTokenRequired,
            "first setup requires a token");
    }

    private static void TestsHomeAssistantAllowedRequests()
    {
        KirieHomeAssistantRules.AssertAllowedRequest("GET", "/api/states");
        KirieHomeAssistantRules.AssertAllowedRequest("GET", "/api/states/light.living_room");
        KirieHomeAssistantRules.AssertAllowedRequest("POST", "/api/services/light/turn_on");
        ExpectThrow(() => KirieHomeAssistantRules.AssertAllowedRequest("POST", "/api/template"), "accepts only the requests", "template command refused");
        ExpectThrow(() => KirieHomeAssistantRules.AssertAllowedRequest("POST", "/api/states/light.kitchen"), "accepts only the requests", "state write refused");
        ExpectThrow(() => KirieHomeAssistantRules.AssertAllowedRequest("GET", "/api/../secrets.yaml"), "accepts only the requests", "traversal refused");
        ExpectThrow(() => KirieHomeAssistantRules.AssertAllowedRequest("GET", "/api/states/light"), "accepts only the requests", "bare entity refused");
        ExpectThrow(() => KirieHomeAssistantRules.AssertAllowedRequest("POST", "/api/services/light/Turn_On"), "accepts only the requests", "uppercase service refused");
    }

    private static void TestsHomeAssistantRequestUrl()
    {
        AssertEqual(
            "http://homeassistant.local:8123/api/states",
            KirieHomeAssistantRules.ResolveRequestUrl("http://homeassistant.local:8123", "GET", "/api/states").ToString(),
            "request url joins base and path");
        AssertEqual(
            "/ha/api/states",
            KirieHomeAssistantRules.ResolveRequestUrl("https://example.com/ha", "GET", "/api/states").AbsolutePath,
            "reverse proxy subpath kept");
        ExpectThrow(
            () => KirieHomeAssistantRules.ResolveRequestUrl("https://example.com/ha", "POST", "/api/template"),
            "accepts only the requests",
            "request url checks the shape first");
    }

    private static void TestsHomeAssistantTokenPreview()
    {
        AssertEqual("••••••••abcd", KirieHomeAssistantRules.ToTokenPreview("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9abcd"), "token preview keeps the tail");
        AssertEqual(string.Empty, KirieHomeAssistantRules.ToTokenPreview(string.Empty), "no token means no preview");
    }

    private static void TestsHomeAssistantRequestErrors()
    {
        using var unauthorized = new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"message":"Invalid auth"}"""),
        };
        var authError = KirieHomeAssistantService.ToRequestError(unauthorized, """{"message":"Invalid auth"}""");
        AssertEqual(true, authError.Message.Contains("rejected the access token (401)"), "401 names the token");
        AssertEqual(true, authError.Message.Contains("Invalid auth"), "401 keeps the detail");

        var networkError = KirieHomeAssistantService.ToNetworkError(
            "https://ha.example",
            new HttpRequestException("fetch failed", new Exception("connection refused")));
        AssertEqual(true, networkError.Message.StartsWith("Could not reach Home Assistant at https://ha.example", StringComparison.Ordinal), "network error names the host");
    }

    private static void TestsWidgetAssetRoute()
    {
        AssertEqual(new KirieWidgetAssetRoute("index.html", string.Empty), KirieWidgetAssetUrls.Resolve("./ui/index.html"), "ui prefix resolves to root");
        AssertEqual(new KirieWidgetAssetRoute("index.html", string.Empty), KirieWidgetAssetUrls.Resolve("ui/index.html"), "ui prefix without dot");
        AssertEqual(new KirieWidgetAssetRoute("assets/index.html", "assets/"), KirieWidgetAssetUrls.Resolve("ui/assets/index.html"), "nested ui asset keeps its prefix");
        AssertEqual(new KirieWidgetAssetRoute("assets/index.html", "assets/"), KirieWidgetAssetUrls.Resolve("assets/index.html"), "bare asset path keeps its prefix");
        AssertEqual(null, KirieWidgetAssetUrls.Resolve("  "), "blank asset path is null");
        AssertEqual(null, KirieWidgetAssetUrls.Resolve("../secret.txt"), "traversal asset path is null");
    }

    private static void TestsMountedAssetPath()
    {
        AssertEqual(
            "/_airi/extensions/airi-plugin-game-chess/sessions/s1/ui/assets/app.js",
            KirieWidgetAssetUrls.BuildMountedAssetPath("airi-plugin-game-chess", "s1", "assets/app.js"),
            "mounted asset path shape");
        AssertEqual(null, KirieWidgetAssetUrls.BuildMountedAssetPath("bad/id", "s1", "assets/app.js"), "unsafe extension id refused");
        AssertEqual(null, KirieWidgetAssetUrls.BuildMountedAssetPath("ext", "s1", "../secret.txt"), "traversal asset refused");
    }

    private static void TestsToolRegistry()
    {
        var registry = new KirieTamagotchiToolRegistry();
        var executed = new List<string>();
        registry.Register(new KirieToolRegistryRecord
        {
            OwnerSessionId = "session-1",
            OwnerExtensionId = "airi-extension-chess",
            OwnerModuleId = "chess",
            Id = "play_chess",
            Title = "Play Chess",
            Description = "Open chess.",
            Keywords = ["chess"],
            Patterns = ["chess"],
            Execute = input =>
            {
                executed.Add(input?.GetRawText() ?? "null");
                return Task.FromResult<JsonElement?>(JsonDocument.Parse("""{"ok":true}""").RootElement.Clone());
            },
        });
        registry.RegisterToolsetPrompt(new KirieToolsetPromptRegistryRecord
        {
            OwnerSessionId = "session-1",
            OwnerExtensionId = "airi-extension-chess",
            OwnerModuleId = "chess",
            Id = "chess-tools",
            Prompt = JsonDocument.Parse("""{"id":"p","content":"Prefer legal chess moves."}""").RootElement.Clone(),
        });

        var descriptors = registry.ListAvailableDescriptorsAsync().GetAwaiter().GetResult();
        AssertEqual(1, descriptors.Count, "one tool descriptor");
        AssertEqual("play_chess", descriptors[0].Id, "tool id");
        var result = registry.InvokeAsync("airi-extension-chess", "play_chess", JsonDocument.Parse("""{"move":"e4"}""").RootElement).GetAwaiter().GetResult();
        AssertEqual(true, result?.GetProperty("ok").GetBoolean() ?? false, "tool executes");
        AssertEqual("""{"move":"e4"}""", executed[0], "tool receives its input");

        registry.UnregisterOwnerScope("session-1", "chess");
        AssertEqual(0, registry.ListAvailableDescriptorsAsync().GetAwaiter().GetResult().Count, "scope unregister removes tools");
        ExpectThrow(
            () => registry.InvokeAsync("airi-extension-chess", "play_chess", null).GetAwaiter().GetResult(),
            "Tamagotchi extension tool not found",
            "missing tool throws");
    }

    private static void TestsManagedSessions()
    {
        var sessions = new KirieManagedExtensionSessions(_ => Task.CompletedTask, _ => Task.CompletedTask);
        var manifest = new KirieExtensionManifest { Id = "ext", Version = "1.0.0" };
        sessions.RegisterLoaded("ext", "session-1", manifest);
        AssertEqual(true, sessions.IsLoadedSession("ext", "session-1"), "exact session matches");
        AssertEqual(false, sessions.IsLoadedSession("ext", "session-2"), "other session does not match");
        AssertEqual(false, sessions.IsLoadedSession("other", "session-1"), "other extension does not match");
        var report = sessions.CleanupAsync("ext").GetAwaiter().GetResult();
        AssertEqual(true, report.Complete, "cleanup completes");
        AssertEqual(false, sessions.IsLoaded("ext"), "cleaned session is gone");
    }

    private static void TestsManifestReader()
    {
        var manifest = KiriePluginManifestReader.Parse(
            """{"manifestVersion":2,"kind":"manifest.extension.airi.moeru.ai","id":"airi-extension-test","version":"1.2.0","engines":{"airi":"*","runtimes":["electron"]},"permissions":{"apis":[{"key":"k","actions":["invoke"]}]},"entrypoints":{"electron":"./extension.mjs"},"kits":{"provides":[{"id":"dev.airi.required","version":"1.0.0","exposure":"local-only"}]}}""",
            "extension.airi.json");
        AssertEqual("airi-extension-test", manifest.Id, "manifest id");
        AssertEqual("1.2.0", manifest.Version, "manifest version");
        AssertEqual("./extension.mjs", manifest.Entrypoints["electron"], "manifest entrypoint");
        AssertEqual(1, manifest.Provides.Count, "manifest provides");
        ExpectThrow(
            () => KiriePluginManifestReader.Parse(
                """{"kind":"manifest.extension.airi.moeru.ai","id":"x"}""",
                "extension.airi.json"),
            "manifestVersion",
            "missing manifest version rejected");
        ExpectThrow(
            () => KiriePluginManifestReader.Parse("not json", "extension.airi.json"),
            "not valid JSON",
            "invalid json rejected");
    }

    private static void TestsPluginActivation()
    {
        var provider = new KirieExtensionManifest
        {
            Id = "provider",
            Version = "1.0.0",
            Runtimes = ["electron"],
            Provides = [new KirieManifestKitProvide("dev.airi.required", "1.0.0", "local-only")],
        };
        var consumer = new KirieExtensionManifest
        {
            Id = "consumer",
            Version = "1.0.0",
            Runtimes = ["electron"],
            Uses = [new KirieManifestKitUse("dev.airi.required", "^1.0.0", false)],
        };
        AssertEqual(0, KiriePluginActivation.CheckActivation([provider, consumer], ["provider", "consumer"]).Count, "provider plus consumer activates");
        AssertEqual(1, KiriePluginActivation.CheckActivation([consumer], ["consumer"]).Count, "missing kit blocks activation");
        AssertEqual(1, KiriePluginActivation.CheckActivation([provider], ["ghost"]).Count, "missing extension blocks activation");
        var badRuntime = new KirieExtensionManifest { Id = "bad", Version = "1.0.0", Runtimes = ["native-only"] };
        AssertEqual(false, KiriePluginActivation.IsSupported(badRuntime), "unknown runtime unsupported");
    }

    private static void TestsRegistrySnapshot()
    {
        var entry = new KirieManifestEntry(
            new KirieExtensionManifest { Id = "ext", Version = "1.0.0" },
            "/root/ext/extension.airi.json",
            "/root/ext");
        var config = new KirieExtensionConfig(["ext"], [], new Dictionary<string, KirieExtensionKnownEntry>(StringComparer.Ordinal)
        {
            ["ext"] = new KirieExtensionKnownEntry("/root/ext/extension.airi.json"),
        });
        var snapshot = KiriePluginRegistry.BuildSnapshot("/root", [entry], config, new HashSet<string>(["ext"], StringComparer.Ordinal));
        AssertEqual("/root", snapshot.Root, "snapshot root");
        AssertEqual(1, snapshot.Plugins.Count, "one plugin in snapshot");
        AssertEqual(true, snapshot.Plugins[0].Enabled, "enabled flag");
        AssertEqual(true, snapshot.Plugins[0].Loaded, "loaded flag");
        AssertEqual(false, snapshot.Plugins[0].IsNew, "known extension is not new");
        AssertEqual("ext:./x?cacheBust=abc", KiriePluginRegistry.AppendCacheBustKey("ext:./x", "abc"), "cache bust appends");
    }

    private static void TestsDirectoryImportContainment()
    {
        var root = Path.Combine(Path.GetTempPath(), "kirie-import-contain");
        AssertEqual(true, KirieDirectoryImporter.IsContainedPath(root, Path.Combine(root, "sub", "file.mjs")), "child path contained");
        AssertEqual(false, KirieDirectoryImporter.IsContainedPath(root, Path.Combine(root, "..", "outside.mjs")), "sibling path escapes");
    }

    private static void TestsDirectoryImporterRoundTrip()
    {
        var home = Path.Combine(Path.GetTempPath(), $"kirie-import-{Guid.NewGuid():N}");
        var source = Path.Combine(home, "source");
        Directory.CreateDirectory(source);
        try
        {
            File.WriteAllText(Path.Combine(source, "extension.mjs"), "export default {}");
            File.WriteAllText(Path.Combine(source, "extension.airi.json"), """
                {"manifestVersion":2,"kind":"manifest.extension.airi.moeru.ai","id":"example-extension","version":"1.0.0",
                 "engines":{"airi":"*","runtimes":["electron"]},"permissions":{},"entrypoints":{"electron":"./extension.mjs"}}
                """);
            var importer = new KirieDirectoryImporter(Path.Combine(home, "managed", "extensions", "v1"));
            importer.Initialize();
            var plan = importer.Prepare(source);
            AssertEqual("example-extension", plan.ExtensionId, "import plan extension id");
            AssertEqual(2, plan.FileCount, "import plan file count");
            var entry = importer.CommitAsync(plan.PlanId).GetAwaiter().GetResult();
            AssertEqual("example-extension", entry.Manifest.Id, "committed manifest id");
            AssertEqual(true, File.Exists(Path.Combine(home, "managed", "extensions", "v1", "example-extension", "extension.mjs")), "committed file copied");
            importer.Dispose();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static void TestsConfigStoreRoundTrip()
    {
        var home = Path.Combine(Path.GetTempPath(), $"kirie-plugin-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        try
        {
            var store = new KiriePluginConfigStore(home);
            AssertEqual(0, store.Load().Enabled.Count, "missing config loads the default");
            var config = new KirieExtensionConfig(["a"], ["a"], new Dictionary<string, KirieExtensionKnownEntry>(StringComparer.Ordinal)
            {
                ["a"] = new KirieExtensionKnownEntry("/root/a/extension.airi.json"),
            });
            store.Save(config);
            var reloaded = store.Load();
            AssertEqual("a", string.Join(',', reloaded.Enabled), "enabled round-trips");
            AssertEqual("/root/a/extension.airi.json", reloaded.Known["a"].Path, "known path round-trips");
            File.WriteAllText(Path.Combine(home, KiriePluginConfigStore.FileName), "{oops");
            AssertEqual(0, store.Load().Enabled.Count, "corrupt config heals to the default");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static void TestsAssetService()
    {
        var service = new KirieExtensionAssetService();
        service.Start();
        ExpectThrow(
            () => service.CreateSession("ext", "1.0.0", "owner-1", "assets/app.js", "assets/", 60_000),
            "base URL is unavailable",
            "missing base url fails closed");
        service.BaseUrl = "http://127.0.0.1:48123";
        var session = service.CreateSession("ext", "1.0.0", "owner-1", "assets/app.js", "assets/", 60_000);
        AssertEqual(true, session.Url.StartsWith("http://127.0.0.1:48123/_airi/extensions/ext/sessions/", StringComparison.Ordinal), "asset url mounts under the base url");
        AssertEqual(true, session.Url.EndsWith("/ui/assets/app.js", StringComparison.Ordinal), "asset url keeps the route path");
        service.RevokeByOwnerSessionId("owner-1");
        ExpectThrow(
            () => service.CreateSession("ext", "1.0.0", "owner-1", "../secret.txt", string.Empty, 60_000),
            "safe extension asset path",
            "traversal route path refused");
    }

    private static void TestsGameletOrchestration()
    {
        var widgets = new FakeGameletWidgets();
        var gamelets = new KirieGameletOrchestration(widgets);
        AssertEqual(false, gamelets.IsOpen("binding-1"), "closed gamelet reports closed");
        ExpectThrow(
            () => gamelets.RequestAsync("binding-1", JsonDocument.Parse("{}").RootElement).GetAwaiter().GetResult(),
            "is not open",
            "request to a closed gamelet throws");
        gamelets.OpenAsync("binding-1", JsonDocument.Parse("""{"fen":"start"}""").RootElement).GetAwaiter().GetResult();
        AssertEqual(true, gamelets.IsOpen("binding-1"), "opened gamelet reports open");
        AssertEqual("extension-ui", widgets.PushedComponent, "gamelet opens the extension-ui widget");
        gamelets.OpenAsync("binding-1").GetAwaiter().GetResult();
        AssertEqual(1, widgets.Updates, "reopen updates the mounted widget");
        var answer = gamelets.RequestAsync("binding-1", JsonDocument.Parse("""{"move":"e4"}""").RootElement).GetAwaiter().GetResult();
        AssertEqual("e4", answer.GetProperty("move").GetString(), "gamelet request round-trips");
        gamelets.CloseAsync("binding-1").GetAwaiter().GetResult();
        AssertEqual(false, gamelets.IsOpen("binding-1"), "closed gamelet reports closed again");
    }

    private static void TestsIoTraceHub()
    {
        var stored = true;
        var hub = new KirieIoTraceHub(() => stored, value => stored = value, now: () => 1000);
        hub.Start();
        try
        {
            var sources = hub.Ingest([
                JsonDocument.Parse("""{"type":"source.started","source":"window:a","epoch":"e1","seq":0,"ts":1000,"clock":"mono:collector"}""").RootElement.Clone(),
                JsonDocument.Parse("""{"type":"instant","source":"window:a","epoch":"e1","seq":1,"ts":1001,"clock":"mono:collector","track":"t","name":"a"}""").RootElement.Clone(),
                JsonDocument.Parse("""{"no":"shape"}""").RootElement.Clone(),
            ]);
            AssertEqual("window:a", string.Join(',', sources), "valid sources returned");
            AssertEqual(1, hub.GetState().Dropped, "invalid record dropped");
            AssertEqual(true, hub.GetState().BufferedRecords > 0, "collecting buffers records");

            var messages = new List<JsonElement>();
            using var viewer = hub.Subscribe(batch => messages.AddRange(batch), JsonDocument.Parse("\"*\"").RootElement);
            hub.Ingest([JsonDocument.Parse("""{"type":"instant","source":"window:a","epoch":"e1","seq":2,"ts":1002,"clock":"mono:collector","track":"t","name":"live"}""").RootElement.Clone()]);
            var kinds = messages.Select(message => message.TryGetProperty("kind", out var kind) ? kind.GetString() : "?").ToList();
            AssertEqual(true, kinds.Contains("caughtUp"), "subscriber sees caughtUp");
            AssertEqual(true, messages.Any(message =>
                message.TryGetProperty("record", out var record)
                && record.TryGetProperty("name", out var name)
                && name.GetString() == "live"), "subscriber sees live records");

            hub.SetCollecting(false);
            AssertEqual(false, stored, "collecting setting persists");
            AssertEqual(1, hub.GetState().BufferedRecords, "collecting off keeps only the pinned source record");

            hub.CloseSource("window:a");
            var lost = new List<JsonElement>();
            using var watcher = hub.Subscribe(batch => lost.AddRange(batch), JsonDocument.Parse("\"*\"").RootElement);
            AssertEqual(true, lost.Any(message =>
                message.TryGetProperty("record", out var record)
                && record.TryGetProperty("type", out var type)
                && type.GetString() == "source.lost"), "closed source reported as lost");

            var dumps = new List<List<JsonElement>>();
            using var flight = hub.OnFlightDump(dump => dumps.Add(dump));
            hub.SetCollecting(true);
            hub.Ingest([
                JsonDocument.Parse("""{"type":"span.begin","source":"window:a","epoch":"e1","seq":3,"ts":1003,"clock":"mono:collector","track":"t","spanId":"s","name":"request"}""").RootElement.Clone(),
                JsonDocument.Parse("""{"type":"span.end","source":"window:a","epoch":"e1","seq":4,"ts":1004,"clock":"mono:collector","track":"t","spanId":"s","status":"error"}""").RootElement.Clone(),
            ]);
            AssertEqual(1, dumps.Count, "failed span emits a flight dump");
        }
        finally
        {
            hub.Dispose();
        }

        var offStored = false;
        var offHub = new KirieIoTraceHub(() => offStored, value => offStored = value, now: () => 1000);
        try
        {
            var seen = new List<JsonElement>();
            using var offViewer = offHub.Subscribe(batch => seen.AddRange(batch), JsonDocument.Parse("\"*\"").RootElement);
            offHub.Ingest([JsonDocument.Parse("""{"type":"instant","source":"window:b","epoch":"e1","seq":0,"ts":1000,"clock":"mono:collector","track":"t","name":"bypass"}""").RootElement.Clone()]);
            AssertEqual(0, offHub.GetState().BufferedRecords, "collecting off keeps no viewer records");
            AssertEqual(true, seen.Any(message =>
                message.TryGetProperty("record", out var record)
                && record.TryGetProperty("name", out var name)
                && name.GetString() == "bypass"), "collecting off still forwards to subscribers");
        }
        finally
        {
            offHub.Dispose();
        }
    }

    private static void TestsIoTraceRecording()
    {
        var home = Path.Combine(Path.GetTempPath(), $"kirie-io-trace-{Guid.NewGuid():N}");
        var stored = false;
        var recording = new KirieIoTraceRecordingService(
            Path.Combine(home, "io-traces"),
            () => stored,
            value => stored = value,
            key => key == "asr.text");
        try
        {
            recording.RecordAsync(JsonDocument.Parse("""{"type":"instant","name":"before"}""").RootElement.Clone()).GetAwaiter().GetResult();
            var started = recording.SetEnabledAsync(true).GetAwaiter().GetResult();
            AssertEqual(true, started.FilePath is not null, "recording starts a file");
            recording.RecordAsync(JsonDocument.Parse("""{"type":"instant","name":"asr","attrs":{"asr.text":"hello","other":"kept"}}""").RootElement.Clone()).GetAwaiter().GetResult();
            recording.RecordAsync(JsonDocument.Parse("""{"type":"instant","name":"second"}""").RootElement.Clone()).GetAwaiter().GetResult();
            recording.SetEnabledAsync(false).GetAwaiter().GetResult();
            recording.RecordAsync(JsonDocument.Parse("""{"type":"instant","name":"after"}""").RootElement.Clone()).GetAwaiter().GetResult();
            var lines = File.ReadAllLines(started.FilePath!).Where(line => line.Length > 0).ToList();
            AssertEqual(2, lines.Count, "only records while enabled land in the file");
            using var first = JsonDocument.Parse(lines[0]);
            AssertEqual(false, first.RootElement.GetProperty("attrs").TryGetProperty("asr.text", out _), "content attribute stripped");
            AssertEqual("kept", first.RootElement.GetProperty("attrs").GetProperty("other").GetString(), "other attribute kept");

            recording.WriteFlightDumpAsync(
                [JsonDocument.Parse("""{"type":"instant","name":"flight"}""").RootElement.Clone()],
                append: false,
                reason: "error").GetAwaiter().GetResult();
            AssertEqual(2, Directory.GetFiles(Path.Combine(home, "io-traces"), "*.jsonl").Length, "flight dump lands in its own file");
        }
        finally
        {
            recording.Dispose();
            Directory.Delete(home, recursive: true);
        }
    }

    private sealed class FakeGameletWidgets : IKirieGameletWidgets
    {
        private readonly HashSet<string> _widgets = new(StringComparer.Ordinal);

        public string? PushedComponent { get; private set; }
        public int Updates { get; private set; }

        public bool HasWidget(string id)
        {
            return _widgets.Contains(id);
        }

        public Task<string> PushWidgetAsync(string id, string componentName, JsonElement componentProps, CancellationToken cancellationToken = default)
        {
            _widgets.Add(id);
            PushedComponent = componentName;
            return Task.FromResult(id);
        }

        public Task UpdateWidgetAsync(string id, JsonElement componentProps, CancellationToken cancellationToken = default)
        {
            Updates += 1;
            return Task.CompletedTask;
        }

        public Task RemoveWidgetAsync(string id, CancellationToken cancellationToken = default)
        {
            _widgets.Remove(id);
            return Task.CompletedTask;
        }

        public Task OpenWindowAsync(string id, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<JsonElement> RequestWidgetIframeAsync(string id, JsonElement payload, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(payload.Clone());
        }
    }

    private static void ExpectThrow(Action action, string contains, string message)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            AssertEqual(true, error.Message.Contains(contains, StringComparison.Ordinal), $"{message} (message: {error.Message})");
            return;
        }

        throw new InvalidOperationException($"Expected an error containing \"{contains}\": {message}");
    }

    private static void ExpectThrow(Func<object?> action, string contains, string message)
    {
        ExpectThrow(() => _ = action(), contains, message);
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"AssertEqual failed [{message}]: expected <{expected}>, actual <{actual}>.");
        }
    }
}
