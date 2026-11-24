/// <summary>
/// W03: AIRI local HTTP server + static asset serving parity (Electron
/// http-server/**: errors, server-manager, server, static-assets).
/// The coordinator wires <see cref="RunAll"/> into Program.cs; no sockets
/// are bound here, only the transport-free decision logic plus the
/// in-process session store.
/// </summary>
internal static class W03HttpServerTests
{
    public static void RunAll()
    {
        TestHttpErrors();
        TestServerManagerOrder();
        TestStaticAssetPaths();
        TestStaticAssetSessionStore();
        TestStaticAssetRouteDecisions();
    }

    private static void TestHttpErrors()
    {
        AssertEqual("Bad Request", AiriHttpError.DefaultHttpMessage(400), "http 400 default");
        AssertEqual("Unauthorized", AiriHttpError.DefaultHttpMessage(401), "http 401 default");
        AssertEqual("Forbidden", AiriHttpError.DefaultHttpMessage(403), "http 403 default");
        AssertEqual("Not Found", AiriHttpError.DefaultHttpMessage(404), "http 404 default");
        AssertEqual("Internal Server Error", AiriHttpError.DefaultHttpMessage(500), "http 500 default");
        AssertEqual("Internal Server Error", AiriHttpError.DefaultHttpMessage(503), "http 5xx default");
        AssertEqual("Request Failed", AiriHttpError.DefaultHttpMessage(405), "http 405 default");
        AssertEqual("Request Failed", AiriHttpError.DefaultHttpMessage(418), "http other default");

        var hidden = new AiriHttpError(401, "CODE", "secret detail", "some reason");
        AssertEqual("Unauthorized", hidden.ClientMessage, "unexposed error hides its message");
        AssertEqual("some reason", hidden.Reason, "error keeps its reason");

        var exposed = new AiriHttpError(400, "CODE", "shown detail", expose: true);
        AssertEqual("shown detail", exposed.ClientMessage, "exposed error shows its message");
    }

    private static void TestServerManagerOrder()
    {
        var events = new List<string>();
        var first = new RecordingServer("a", events);
        var second = new RecordingServer("b", events);

        // The built-in factory orders auth, then static assets, then extras.
        var manager = AiriBuiltInServer.Create(authServer: first, staticAssetServer: second);
        manager.StartAsync().GetAwaiter().GetResult();
        manager.StartAsync().GetAwaiter().GetResult();
        AssertEqual("start:a,start:b", string.Join(',', events), "servers start in order, once");
        AssertEqual(1, first.Starts, "idempotent start");

        manager.StopAsync().GetAwaiter().GetResult();
        manager.StopAsync().GetAwaiter().GetResult();
        AssertEqual("start:a,start:b,stop:b,stop:a", string.Join(',', events), "servers stop in reverse order, once");
        AssertEqual(1, first.Stops, "idempotent stop");

        // A fresh manager with extras keeps the same ordering contract.
        var extra = new RecordingServer("c", events);
        events.Clear();
        var composed = AiriBuiltInServer.Create(authServer: first, servers: [second, extra]);
        composed.StartAsync().GetAwaiter().GetResult();
        AssertEqual("start:a,start:b,start:c", string.Join(',', events), "extras start after auth");
    }

    private static void TestStaticAssetPaths()
    {
        AssertEqual("dist/ui/index.html", AiriStaticAssetPaths.NormalizeStaticAssetPath("dist/ui/index.html"), "valid asset path");
        AssertEqual(
            "dist/ui/file name.html",
            AiriStaticAssetPaths.NormalizeStaticAssetPath("dist\\ui\\file%20name.html"),
            "backslash and encoding normalize");
        AssertEqual(null, AiriStaticAssetPaths.NormalizeStaticAssetPath("./dist/ui/index.html"), "dot segment rejected");
        AssertEqual(null, AiriStaticAssetPaths.NormalizeStaticAssetPath("../secret.txt"), "parent traversal rejected");
        AssertEqual(null, AiriStaticAssetPaths.NormalizeStaticAssetPath("dist/../ui/index.html"), "mid-path traversal rejected");
        AssertEqual(null, AiriStaticAssetPaths.NormalizeStaticAssetPath(""), "empty path rejected");
        AssertEqual(null, AiriStaticAssetPaths.NormalizeStaticAssetPath("   "), "blank path rejected");
        AssertEqual(null, AiriStaticAssetPaths.NormalizeStaticAssetPath("safe%2F..%2Fsecret.txt"), "encoded separator rejected");
        AssertEqual(null, AiriStaticAssetPaths.NormalizeStaticAssetPath("a%/b"), "bad escape rejected");

        var parsed = AiriStaticAssetPaths.ParseStaticAssetRequestPath(
            "/_airi/extensions/airi-plugin-game-chess/sessions/asset-session-1/ui/dist/ui/index.html");
        AssertEqual("airi-plugin-game-chess", parsed?.ExtensionId, "parsed extension id");
        AssertEqual("asset-session-1", parsed?.AssetSessionId, "parsed asset session id");
        AssertEqual("dist/ui/index.html", parsed?.AssetPath, "parsed asset path");
        AssertEqual(null, AiriStaticAssetPaths.ParseStaticAssetRequestPath("/_airi/extensions/p/sessions/s/ui/../../etc/passwd"), "route traversal rejected");
        AssertEqual(null, AiriStaticAssetPaths.ParseStaticAssetRequestPath("/_airi/extensions/a/ui/b/ui/index.html"), "missing sessions segment rejected");
        AssertEqual(null, AiriStaticAssetPaths.ParseStaticAssetRequestPath("/_airi/extensions//sessions/s/ui/index.html"), "empty extension rejected");
        AssertEqual(null, AiriStaticAssetPaths.ParseStaticAssetRequestPath("/_airi/extensions/p%/sessions/s/ui/index.html"), "bad extension escape rejected");

        AssertEqual(
            "/_airi/extensions/airi-plugin-game-chess/sessions/asset-session-1/ui/dist/ui/index.html",
            AiriStaticAssetPaths.BuildMountedStaticAssetPath(
                "airi-plugin-game-chess",
                "asset-session-1",
                "dist/ui/index.html"),
            "mounted path builds");
        AssertEqual(
            "/_airi/extensions/airi-plugin-game-chess/sessions/asset-session-1/ui/dist/ui/file%20name.html",
            AiriStaticAssetPaths.BuildMountedStaticAssetPath(
                "airi-plugin-game-chess",
                "asset-session-1",
                "dist/ui/file name.html"),
            "mounted path encodes segments");
        AssertEqual(null, AiriStaticAssetPaths.BuildMountedStaticAssetPath("bad/id", "s", "a/b"), "unsafe extension rejected");
        AssertEqual(
            "/_airi/extensions/e/sessions/s/ui/a/b",
            AiriStaticAssetPaths.BuildMountedStaticAssetPath("e", "s", "a/b"),
            "built path parses back");
        var roundTrip = AiriStaticAssetPaths.ParseStaticAssetRequestPath(
            AiriStaticAssetPaths.BuildMountedStaticAssetPath("e", "s", "a/b"));
        AssertEqual("a/b", roundTrip?.AssetPath, "built path round-trips");

        var root = Path.Combine(Path.GetTempPath(), "w03-assets-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "ui", "assets"));
            File.WriteAllText(Path.Combine(root, "ui", "assets", "app.js"), "ok");
            var resolved = AiriStaticAssetPaths.ResolveStaticAssetFilePath(root, "ui/assets/app.js");
            AssertEqual(true, resolved is not null, "file inside root resolves");
            AssertEqual("ok", File.ReadAllText(resolved!), "resolved file reads");
            AssertEqual(null, AiriStaticAssetPaths.ResolveStaticAssetFilePath(root, "../outside.txt"), "escape resolves to null");
            AssertEqual(null, AiriStaticAssetPaths.ResolveStaticAssetFilePath(root, "ui/assets/missing.js"), "missing file resolves to null");
            AssertEqual(null, AiriStaticAssetPaths.ResolveStaticAssetFilePath(Path.Combine(root, "nope"), "ui/a.js"), "missing root resolves to null");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void TestStaticAssetSessionStore()
    {
        var now = 1000L;
        var store = new AiriStaticAssetSessionStore(() => now);
        var session = store.CreateSession(new AiriStaticAssetSessionCreateInput(
            "airi-plugin-game-chess",
            "0.1.0",
            "plugin-session-1",
            "",
            30_000));

        AssertEqual(true, session.AssetSessionId.Length > 0, "opaque session id");
        AssertEqual(true, session.CookieName.Contains(session.AssetSessionId, StringComparison.Ordinal), "cookie names the session");
        AssertEqual(true, session.CookieValue.Length > 0, "opaque cookie value");

        var valid = store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            "airi-plugin-game-chess",
            "0.1.0",
            session.AssetSessionId,
            "assets/index.js",
            session.CookieValue));
        AssertEqual(true, valid.Ok, "matching request validates");

        var wrongExtension = store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            "other-plugin",
            "0.1.0",
            session.AssetSessionId,
            "index.html",
            session.CookieValue));
        AssertEqual("EXTENSION_ASSET_EXTENSION_MISMATCH", wrongExtension.Error?.Code, "extension mismatch code");

        var wrongCookie = store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            "airi-plugin-game-chess",
            "0.1.0",
            session.AssetSessionId,
            "index.html",
            "wrong-cookie"));
        AssertEqual("EXTENSION_ASSET_COOKIE_MISMATCH", wrongCookie.Error?.Code, "cookie mismatch code");

        var noCookie = store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            "airi-plugin-game-chess",
            "0.1.0",
            session.AssetSessionId,
            "index.html",
            null));
        AssertEqual("EXTENSION_ASSET_COOKIE_MISSING", noCookie.Error?.Code, "missing cookie code");

        var wrongVersion = store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            "airi-plugin-game-chess",
            "0.2.0",
            session.AssetSessionId,
            "index.html",
            session.CookieValue));
        AssertEqual("EXTENSION_ASSET_VERSION_MISMATCH", wrongVersion.Error?.Code, "version mismatch code");

        AssertEqual(
            "EXTENSION_ASSET_PATH_EMPTY",
            store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
                "airi-plugin-game-chess", "0.1.0", session.AssetSessionId, "  ", session.CookieValue)).Error?.Code,
            "empty path code");

        // Directory prefixes allow their subtree, exact prefixes only themselves.
        var directory = store.CreateSession(new AiriStaticAssetSessionCreateInput(
            "airi-plugin-game-chess", "0.1.0", "plugin-session-1", "assets/", 30_000));
        var exact = store.CreateSession(new AiriStaticAssetSessionCreateInput(
            "airi-plugin-game-chess", "0.1.0", "plugin-session-2", "assets", 30_000));
        AssertEqual(true, store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            "airi-plugin-game-chess", "0.1.0", directory.AssetSessionId, "assets/index.js", directory.CookieValue)).Ok, "directory prefix allows subtree");
        AssertEqual(true, store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            "airi-plugin-game-chess", "0.1.0", exact.AssetSessionId, "assets", exact.CookieValue)).Ok, "exact prefix allows itself");
        AssertEqual(
            "EXTENSION_ASSET_PATH_PREFIX_MISMATCH",
            store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
                "airi-plugin-game-chess", "0.1.0", exact.AssetSessionId, "assets/index.js", exact.CookieValue)).Error?.Code,
            "exact prefix refuses children");
        AssertEqual(
            "EXTENSION_ASSET_PATH_PREFIX_MISMATCH",
            store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
                "airi-plugin-game-chess", "0.1.0", directory.AssetSessionId, "other/index.js", directory.CookieValue)).Error?.Code,
            "directory prefix refuses siblings");

        foreach (var badTtl in new long[] { 0, -1 })
        {
            try
            {
                store.CreateSession(new AiriStaticAssetSessionCreateInput("e", "1", "o", "", badTtl));
                throw new InvalidOperationException("Expected a bad TTL to throw.");
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }

        try
        {
            store.CreateSession(new AiriStaticAssetSessionCreateInput("e", "1", "o", "../", 1000));
            throw new InvalidOperationException("Expected a traversal prefix to throw.");
        }
        catch (ArgumentException)
        {
        }

        now = 2000;
        var refreshed = store.RefreshSession(session.AssetSessionId);
        AssertEqual(session.AssetSessionId, refreshed?.AssetSessionId, "refresh keeps the session");
        AssertEqual(32000L, refreshed?.ExpiresAt, "refresh extends from now");

        AssertEqual(session.AssetSessionId, store.RevokeSession(session.AssetSessionId)?.AssetSessionId, "revoke returns the session");
        AssertEqual(
            "EXTENSION_ASSET_SESSION_NOT_FOUND",
            store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
                "airi-plugin-game-chess", "0.1.0", session.AssetSessionId, "index.html", session.CookieValue)).Error?.Code,
            "revoked session unknown");

        now = 31_001;
        AssertEqual(
            "EXTENSION_ASSET_SESSION_EXPIRED",
            store.ValidateRequest(new AiriStaticAssetSessionValidateInput(
                "airi-plugin-game-chess", "0.1.0", directory.AssetSessionId, "assets/index.js", directory.CookieValue)).Error?.Code,
            "expired session code");

        var extraChess = store.CreateSession(new AiriStaticAssetSessionCreateInput(
            "airi-plugin-game-chess", "0.1.0", "plugin-session-9", "", 30_000));
        var extraGo = store.CreateSession(new AiriStaticAssetSessionCreateInput(
            "airi-plugin-game-go", "0.1.0", "plugin-session-9", "", 30_000));
        AssertEqual(1, store.RevokeByOwnerSessionId("plugin-session-2").Count, "revoke by owner");
        AssertEqual(extraChess.AssetSessionId, store.RevokeByExtensionId("airi-plugin-game-chess")[0].AssetSessionId, "revoke by extension");
        AssertEqual(extraGo.AssetSessionId, store.RevokeAll()[0].AssetSessionId, "revoke all drains the store");
    }

    private static void TestStaticAssetRouteDecisions()
    {
        AiriStaticAssetRouteOutcome Answer(string method, string path, string? cookie)
        {
            var handler = new AiriStaticAssetRouteHandler(
                (extensionId, assetSessionId, assetPath, cookieValue) =>
                    Task.FromResult(cookieValue == "good"
                        ? AiriStaticAssetValidationResult.Valid(new AiriStaticAssetSession(
                            assetSessionId,
                            AiriStaticAssetSessionStore.CreateCookieName(assetSessionId),
                            "good",
                            "/",
                            9999))
                        : AiriStaticAssetValidationResult.Invalid("EXTENSION_ASSET_COOKIE_MISSING", "nope")),
                _ => null,
                (extensionId, assetPath) =>
                    Task.FromResult(assetPath == "assets/app.js"
                        ? AiriStaticAssetResolveResult.Found("/root/ui/assets/app.js", 2, DateTimeOffset.UtcNow)
                        : AiriStaticAssetResolveResult.Failed(new AiriHttpError(404, "EXTENSION_ASSET_NOT_FOUND", "Not Found"))));
            return handler.HandleAsync(method, path, cookie).GetAwaiter().GetResult();
        }

        const string path = "/_airi/extensions/e/sessions/s1/ui/assets/app.js";
        const string cookie = "airi_extension_asset_session_s1=good";

        var methodNotAllowed = Answer("POST", path, cookie);
        AssertEqual(405, methodNotAllowed.StatusCode, "post refused");

        var invalidRoute = Answer("GET", "/_airi/extensions/e/ui/assets/app.js", cookie);
        AssertEqual(401, invalidRoute.StatusCode, "malformed route unauthorized");

        var noCookie = Answer("GET", path, null);
        AssertEqual(401, noCookie.StatusCode, "missing cookie unauthorized");
        AssertEqual("Unauthorized", noCookie.ErrorBody, "client message hides details");

        var ok = Answer("GET", path, cookie);
        AssertEqual(200, ok.StatusCode, "valid request resolves");
        AssertEqual("/root/ui/assets/app.js", ok.FilePath, "resolved file");

        var missing = Answer("GET", "/_airi/extensions/e/sessions/s1/ui/assets/nope.js", cookie);
        AssertEqual(404, missing.StatusCode, "missing asset not found");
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

    private sealed class RecordingServer(string key, List<string> events) : IAiriServerManager
    {
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public string Key => key;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            Starts++;
            events.Add($"start:{key}");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            Stops++;
            events.Add($"stop:{key}");
            return Task.CompletedTask;
        }
    }
}
