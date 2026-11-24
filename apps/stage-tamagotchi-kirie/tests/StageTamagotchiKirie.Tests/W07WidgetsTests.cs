using System.Text.Json;
using Godot;

/// <summary>
/// Covers the W07 widgets/onboarding/i18n/tray backend ports. Engine-free logic
/// only: window, tray, and Eventa wiring stay in the host and are exercised by
/// the coordinator. The coordinator calls <see cref="RunAll"/> from Program.cs.
/// </summary>
internal static class W07WidgetsTests
{
    public static void RunAll()
    {
        TestsWidgetValidation();
        TestsWidgetIframeCoordinator();
        TestsOnboardingPlacement();
        TestsAppPreferences();
        TestsArtistryHelpers();
    }

    private static void TestsWidgetValidation()
    {
        AssertEqual("widget-1", DahliaWidgetValidation.NormalizeOptionalWidgetId("  widget-1  "), "widget id trims");
        AssertEqual(null, DahliaWidgetValidation.NormalizeOptionalWidgetId("   "), "blank widget id reads as missing");
        AssertEqual("widget-1", DahliaWidgetValidation.NormalizeRequiredWidgetId(" widget-1 ", "id required"), "required widget id trims");
        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.NormalizeRequiredWidgetId("  ", "id required"),
            "id required",
            "blank required widget id throws");

        var add = DahliaWidgetValidation.ValidateAdd(new WidgetMutationPayload(
            " widget-1 ", " weather ", new Dictionary<string, JsonElement>(), true, null,
            new WidgetWindowSizePayload(620, 480, 320, null, null, null), 2500.9));
        AssertEqual("widget-1", add.Id, "add id normalized");
        AssertEqual("weather", add.ComponentName, "add component name trimmed");
        AssertEqual(2500d, add.TtlMs, "add ttl floored");
        AssertEqual(620, add.WindowSize!.Width, "add window width kept");
        AssertEqual(320, add.WindowSize.MinWidth, "add window constraint kept");

        var addDefault = DahliaWidgetValidation.ValidateAdd(new WidgetMutationPayload(
            null, "weather", null, null, null, null, null));
        AssertEqual(null, addDefault.Id, "add without id stays id-less");
        AssertEqual(0, addDefault.ComponentProps.Count, "add without props reads as empty");
        AssertEqual(0d, addDefault.TtlMs, "add without ttl lives until closed");

        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateAdd(new WidgetMutationPayload(null, "   ", null, null, null, null, null)),
            "componentName is required to spawn a widget.",
            "blank component name refused");
        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateAdd(new WidgetMutationPayload(null, "weather", null, null, null,
                new WidgetWindowSizePayload(0, 320, null, null, null, null), null)),
            "windowSize must contain a positive finite width and height.",
            "zero window width refused");
        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateAdd(new WidgetMutationPayload(null, "weather", null, null, null, null, -1)),
            "ttlMs must be a non-negative finite number.",
            "negative ttl refused");

        var update = DahliaWidgetValidation.ValidateUpdate(new WidgetMutationPayload(
            " widget-1 ", null, new Dictionary<string, JsonElement>(), false, null, null, 1500.4));
        AssertEqual("widget-1", update.Id, "update id normalized");
        AssertEqual(1500d, update.TtlMs, "update ttl floored");
        AssertEqual(false, update.AlwaysOnTop, "explicit unpin survives validation");

        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateUpdate(new WidgetMutationPayload("   ", null, null, null, null, null, null)),
            "id is required to update a widget.",
            "blank update id refused");

        var evt = DahliaWidgetValidation.ValidateWidgetIframeEvent(new Dictionary<string, JsonElement>());
        AssertEqual(0, evt.Count, "iframe event passes through");
        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateWidgetIframeEvent(null),
            "iframe event must be a plain object.",
            "missing iframe event refused");

        var success = DahliaWidgetValidation.ValidateWidgetIframeRequestResult(
            new WidgetIframeRequestResultPayload(
                " kit-module:board ", " req-1 ", true,
                JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["fen"] = "fen-after-request" }),
                null));
        AssertEqual("kit-module:board", success.Id, "iframe result id trimmed");
        AssertEqual("req-1", success.RequestId, "iframe result request id trimmed");
        AssertEqual("fen-after-request", ((WidgetIframeRequestSuccess)success).Result["fen"].GetString(), "iframe result payload kept");

        var failure = DahliaWidgetValidation.ValidateWidgetIframeRequestResult(
            new WidgetIframeRequestResultPayload("kit-module:board", "req-1", false, null, "Board rejected request."));
        AssertEqual("Board rejected request.", ((WidgetIframeRequestFailure)failure).Error, "iframe failure error kept");

        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateWidgetIframeRequestResult(null),
            "iframe request result must be a plain object.",
            "missing iframe result refused");
        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateWidgetIframeRequestResult(
                new WidgetIframeRequestResultPayload("id", "req", null, null, null)),
            "iframe request result ok must be a boolean.",
            "missing iframe result ok refused");
        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateWidgetIframeRequestResult(
                new WidgetIframeRequestResultPayload("id", "req", true, null, null)),
            "iframe request result payload must be a plain object.",
            "missing iframe success payload refused");
        AssertThrows<ArgumentException>(
            () => DahliaWidgetValidation.ValidateWidgetIframeRequestResult(
                new WidgetIframeRequestResultPayload("id", "req", false, null, "  ")),
            "iframe request result error is required.",
            "missing iframe failure error refused");
    }

    private static void TestsWidgetIframeCoordinator()
    {
        WidgetIframeRequestPayload? emitted = null;
        using var coordinator = new WidgetIframeRequestCoordinator(
            _ => true,
            id => id == "kit-module:board",
            request => emitted = request);

        var payload = new Dictionary<string, JsonElement>
        {
            ["action"] = JsonSerializer.SerializeToElement("snapshot"),
        };
        var task = coordinator.RequestWidgetIframeAsync("kit-module:board", payload, timeoutMs: 5000);
        AssertEqual("kit-module:board", emitted!.Id, "iframe request emitted for the widget");
        AssertEqual(false, string.IsNullOrEmpty(emitted!.RequestId), "iframe request carries a correlation id");

        coordinator.PublishResult(new WidgetIframeRequestSuccess(
            "kit-module:board",
            emitted!.RequestId,
            new Dictionary<string, JsonElement>
            {
                ["fen"] = JsonSerializer.SerializeToElement("fen-after-request"),
            }));
        var result = task.GetAwaiter().GetResult();
        AssertEqual("fen-after-request", result["fen"].GetString(), "iframe request resolves with the response");

        // A result for another widget must not settle the pending request.
        var second = coordinator.RequestWidgetIframeAsync("kit-module:board", payload, timeoutMs: 5000);
        coordinator.PublishResult(new WidgetIframeRequestSuccess(
            "kit-module:clock", "other-request", new Dictionary<string, JsonElement>()));
        AssertEqual(false, second.IsCompleted, "mismatched widget results are ignored");
        coordinator.PublishResult(new WidgetIframeRequestFailure(
            "kit-module:board", emitted!.RequestId, "Board rejected request."));
        AssertThrows<InvalidOperationException>(
            () => second.GetAwaiter().GetResult(),
            "Board rejected request.",
            "iframe failure rejects the pending request");

        // Closing the widget rejects what is still pending.
        var third = coordinator.RequestWidgetIframeAsync("kit-module:board", payload, timeoutMs: 30000);
        coordinator.RejectPending("kit-module:board");
        AssertThrows<InvalidOperationException>(
            () => third.GetAwaiter().GetResult(),
            WidgetIframeRequestCoordinator.ClosedMessage,
            "closed widget rejects pending requests");

        AssertThrows<ArgumentException>(
            () => coordinator.RequestWidgetIframeAsync("missing", payload),
            "Gamelet `missing` is not open.",
            "requests need an open widget");
        AssertThrows<InvalidOperationException>(
            () => coordinator.RequestWidgetIframeAsync("no-relay", payload),
            "Gamelet iframe relay is not available.",
            "requests need a mounted relay");

        var timeoutTask = coordinator.RequestWidgetIframeAsync("kit-module:board", payload, timeoutMs: 50);
        AssertThrows<TimeoutException>(
            () => timeoutTask.GetAwaiter().GetResult(),
            "Gamelet request timed out after 50ms.",
            "requests time out");
    }

    private static void TestsOnboardingPlacement()
    {
        var workArea = new Rect2I(new Vector2I(0, 0), new Vector2I(1920, 1080));
        var anchor = new Rect2I(new Vector2I(100, 100), new Vector2I(1000, 650));
        var aside = OnboardingPlacement.ComputeAdjacentPosition(
            anchor, new Vector2I(450, 600), workArea);
        AssertEqual(new Vector2I(1116, 125), aside.Position, "main window moves right of onboarding");
        AssertEqual(new Vector2I(450, 600), aside.Size, "main window keeps its size when it fits");
        AssertEqual(1f, aside.Scale, "fitting target keeps full scale");

        var crowded = OnboardingPlacement.ComputeAdjacentPosition(
            new Rect2I(new Vector2I(1400, 100), new Vector2I(500, 650)),
            new Vector2I(450, 600),
            workArea);
        AssertEqual(true, crowded.Position.X < 1400, "crowded anchor pushes the window left");

        var tiny = OnboardingPlacement.ComputeAdjacentPosition(
            new Rect2I(new Vector2I(0, 0), new Vector2I(1900, 1060)),
            new Vector2I(450, 600),
            new Rect2I(new Vector2I(0, 0), new Vector2I(800, 600)));
        AssertEqual(true, tiny.Scale >= 0.5f, "tiny work areas respect the minimum scale");
        AssertEqual(true, tiny.Size.X <= 800 && tiny.Size.Y <= 600, "scaled target fits the work area");
    }

    private static void TestsAppPreferences()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"w07-prefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var preferences = new DahliaAppPreferences(directory);
            AssertEqual("en", preferences.Current.Language, "locale defaults to English");
            AssertEqual(false, preferences.Current.HideAppIcon, "app icon starts visible");

            preferences.Update(language: " ja ", hideAppIcon: true);
            AssertEqual("ja", preferences.Current.Language, "locale trims before saving");
            AssertEqual(true, preferences.Current.HideAppIcon, "app icon preference saves");

            var reloaded = new DahliaAppPreferences(directory);
            AssertEqual("ja", reloaded.Current.Language, "locale survives reload");
            AssertEqual(true, reloaded.Current.HideAppIcon, "app icon preference survives reload");

            File.WriteAllText(Path.Combine(directory, DahliaAppPreferences.FileName), "{broken");
            var fallback = new DahliaAppPreferences(directory);
            AssertEqual("en", fallback.Current.Language, "corrupt prefs fall back to English");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        AssertEqual(null, DahliaAppPreferences.NormalizeLanguage("  "), "blank locale reads as missing");
    }

    private static void TestsArtistryHelpers()
    {
        var first = ArtistryBridge.BuildHeadlessFingerprint("a cat", "model", "comfyui", "{}", "image-bytes", "{}");
        var same = ArtistryBridge.BuildHeadlessFingerprint("a cat", "model", "comfyui", "{}", "image-bytes", "{}");
        var other = ArtistryBridge.BuildHeadlessFingerprint("a dog", "model", "comfyui", "{}", "image-bytes", "{}");
        AssertEqual(first, same, "identical headless requests share a fingerprint");
        AssertEqual(false, first == other, "different prompts fingerprint differently");

        var parsed = ArtistryBridge.RobustParse(JsonSerializer.SerializeToElement(
            new Dictionary<string, string> { ["provider"] = "comfyui" }));
        AssertEqual(true, parsed.ContainsKey("provider"), "object records pass through");
        var fromString = ArtistryBridge.RobustParse(
            JsonSerializer.SerializeToElement("{\"a\":1}"));
        AssertEqual(true, fromString.ContainsKey("a"), "json strings parse");
        AssertEqual(0, ArtistryBridge.RobustParse(JsonSerializer.SerializeToElement("nope")).Count, "invalid json reads as empty");
        AssertEqual(0, ArtistryBridge.RobustParse(null).Count, "missing config reads as empty");

        AssertEqual("short", ArtistryBridge.TruncatePrompt("short"), "short prompts pass through");
        AssertEqual(true, ArtistryBridge.TruncatePrompt(new string('p', 500)).EndsWith("..."), "long prompts truncate");

        using var replicateDoc = JsonDocument.Parse("{\"output\":[\"https://example.com/a.png\"]}");
        AssertEqual("https://example.com/a.png", ArtistryBridge.FindReplicateImage(replicateDoc.RootElement), "replicate output url extracted");
        using var replicateObject = JsonDocument.Parse("{\"output\":{\"url\":\"https://example.com/b.png\"}}");
        AssertEqual("https://example.com/b.png", ArtistryBridge.FindReplicateImage(replicateObject.RootElement), "replicate object url extracted");
        using var replicateEmpty = JsonDocument.Parse("{\"output\":[]}");
        AssertEqual(null, ArtistryBridge.FindReplicateImage(replicateEmpty.RootElement), "empty replicate output reads as missing");

        using var geminiDoc = JsonDocument.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hi\"},{\"inlineData\":{\"mimeType\":\"image/png\",\"data\":\"AAAA\"}}]}}]}");
        AssertEqual(
            "data:image/png;base64,AAAA",
            ArtistryBridge.FindGeminiImage(geminiDoc.RootElement),
            "gemini inline image extracted");
        using var geminiEmpty = JsonDocument.Parse("{\"candidates\":[]}");
        AssertEqual(null, ArtistryBridge.FindGeminiImage(geminiEmpty.RootElement), "gemini without images reads as missing");

        var placeholders = ArtistryBridge.ReplacePlaceholders(
            System.Text.Json.Nodes.JsonNode.Parse("{\"a\":\"say {{PROMPT}} to {{IMAGE}}\",\"n\":{\"b\":[\"{{PROMPT}}\"]}}"),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["{{PROMPT}}"] = "hello",
                ["{{IMAGE}}"] = "img.png",
            });
        AssertEqual(
            "say hello to img.png",
            placeholders!["a"]!.GetValue<string>(),
            "placeholders replace in objects");
        AssertEqual("hello", placeholders!["n"]!["b"]![0]!.GetValue<string>(), "placeholders replace in nested arrays");

        var comfyPush = ArtistryBridgeService.CoercePushTtl(new WidgetMutationPayload(
            "id", "comfy", new Dictionary<string, JsonElement>(), null, null, null, 5000));
        AssertEqual(0d, comfyPush.TtlMs, "living-wall push forces infinite ttl");
        var plainPush = ArtistryBridgeService.CoercePushTtl(new WidgetMutationPayload(
            "id", "weather", new Dictionary<string, JsonElement>(), null, null, null, 5000));
        AssertEqual(5000d, plainPush.TtlMs, "plain push keeps its ttl");

        using var historyDoc = JsonDocument.Parse(
            "{\"abc\":{\"outputs\":{\"7\":{\"images\":[{\"filename\":\"out.png\",\"subfolder\":\"\",\"type\":\"output\"}]}}}}");
        AssertEqual(
            "http://localhost:8188/view?filename=out.png&subfolder=&type=output",
            ArtistryBridge.FindHistoryImage(historyDoc.RootElement.GetProperty("abc"), "http://localhost:8188"),
            "comfyui history image url built");

        var replicateInput = ArtistryBridge.BuildReplicateInput(
            new ArtistryRequest(
                "a cat",
                null, null, null, null,
                new Dictionary<string, JsonElement>
                {
                    ["aspect_ratio"] = JsonSerializer.SerializeToElement("1:1"),
                }),
            "16:9",
            4);
        AssertEqual("1:1", replicateInput["aspect_ratio"]!.GetValue<string>(), "replicate overrides win over defaults");
        AssertEqual("a cat", replicateInput["prompt"]!.GetValue<string>(), "replicate prompt injected");

        var storeDirectory = Path.Combine(Path.GetTempPath(), $"w07-artistry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(storeDirectory);
        try
        {
            var store = new ArtistryConfigStore(storeDirectory);
            AssertEqual("none", store.Current.Provider, "artistry starts disabled");
            AssertEqual(
                "http://localhost:8188",
                store.Current.Globals["comfyuiServerUrl"].GetString(),
                "artistry globals carry comfy defaults");
            store.Update("ComfyUI", null);
            AssertEqual("comfyui", store.Current.Provider, "artistry provider lowercases on save");
            AssertEqual("comfyui", new ArtistryConfigStore(storeDirectory).Current.Provider, "artistry provider survives reload");
        }
        finally
        {
            Directory.Delete(storeDirectory, recursive: true);
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string label)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected {label} to be '{expected}', got '{actual}'.");
    }

    private static void AssertThrows<TError>(Action action, string message, string label)
        where TError : Exception
    {
        try
        {
            action();
        }
        catch (TError error)
        {
            AssertEqual(message, error.Message, $"{label} message");
            return;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException(
                $"Expected {label} to throw {typeof(TError).Name}, got {error.GetType().Name}: {error.Message}.");
        }

        throw new InvalidOperationException($"Expected {label} to throw {typeof(TError).Name}, but nothing threw.");
    }
}
