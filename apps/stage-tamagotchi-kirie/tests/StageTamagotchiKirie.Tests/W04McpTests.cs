using System.Text.Json.Nodes;

/// <summary>
/// MCP host tests (W04): config parsing, exposure policy, wire helpers, and
/// the manager's session lifecycle against fake connections. Real processes
/// never spawn here; the stdio connection is covered by construction review
/// and by the manager exercising the same interface.
/// </summary>
internal static class W04McpTests
{
    public static void RunAll()
    {
        TestsQualifiedToolNames();
        TestsDefaultBundledToolExposure();
        TestsExposurePolicy();
        TestsConfigParser();
        TestsNormalizeCallToolResult();
        TestsPagedToolCollection();
        TestsPreparedTerminalValidation();
        TestsNoticeValidation();
        TestsTurboGuidanceAndPreparation();
        TestsTerminalExecDescription();
        TestsManagerLifecycle();
        TestsManagerCallTool();
        TestsManagerApprovalRequired();
        TestsManagerDiscoveryFailures();
        TestsManagerConfigText();
        TestsManagerTestServer();
        TestsManagerBundledStateReaders();
    }

    private sealed class FakeMcpConnection : IMcpServerConnection
    {
        public int? Pid => 101;

        public Func<string?, CancellationToken, Task<(List<JsonObject> Tools, string? NextCursor)>>? Pages;

        public List<string?> SeenCursors = new();

        public Func<string, JsonObject?, Task<JsonObject>>? OnCall;

        public List<(string Tool, JsonObject Args)> Calls = new();

        public string Stderr = string.Empty;

        public int Closes;

        public bool Disposed;

        private static JsonObject Tool(string name)
        {
            return new JsonObject { ["name"] = name, ["inputSchema"] = new JsonObject { ["type"] = "object" } };
        }

        public async Task<IReadOnlyList<JsonObject>> ListToolsAsync(CancellationToken cancellationToken)
        {
            if (Pages is null)
                return Array.Empty<JsonObject>();
            var tools = new List<JsonObject>();
            string? cursor = null;
            do
            {
                SeenCursors.Add(cursor);
                var (page, next) = await Pages(cursor, cancellationToken);
                tools.AddRange(page);
                cursor = next;
            }
            while (cursor is not null);
            return tools;
        }

        public Task<JsonObject> CallToolAsync(string toolName, JsonObject? arguments, JsonObject? meta, CancellationToken cancellationToken)
        {
            Calls.Add((toolName, arguments ?? new JsonObject()));
            if (OnCall is null)
                return Task.FromResult(new JsonObject { ["content"] = new JsonArray() });
            return OnCall(toolName, arguments);
        }

        public Task<JsonObject> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
        {
            return Task.FromResult(new JsonObject());
        }

        public string ReadStderrTail(int maxChars)
        {
            return Stderr.Length <= maxChars ? Stderr : Stderr[^maxChars..];
        }

        public Task CloseAsync()
        {
            Closes++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            Disposed = true;
        }

        public static List<JsonObject> Tools(params string[] names)
        {
            return names.Select(Tool).ToList();
        }
    }

    private static KirieMcpManager ManagerFor(string dir, Dictionary<string, FakeMcpConnection> fakes, Func<string, FakeMcpConnection>? fallback = null)
    {
        return new KirieMcpManager(
            (request, _) =>
            {
                if (fakes.TryGetValue(request.Name, out var fake))
                    return Task.FromResult<IMcpServerConnection>(fake);
                if (fallback is not null)
                    return Task.FromResult<IMcpServerConnection>(fallback(request.Name));
                throw new InvalidOperationException($"no fake for {request.Name}");
            },
            dir);
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"kirie-mcp-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TestsQualifiedToolNames()
    {
        var (server, tool) = KirieMcpProtocol.ParseQualifiedToolName("memory::read");
        AssertEqual("memory", server, "qualified server name");
        AssertEqual("read", tool, "qualified tool name");
        var nested = KirieMcpProtocol.ParseQualifiedToolName("terminal::scope::exec");
        AssertEqual("terminal", nested.ServerName, "nested qualified server");
        AssertEqual("scope::exec", nested.ToolName, "nested qualified tool keeps its colons");

        foreach (var bad in new[] { "nope", "::tool", "server::", "", "::" })
        {
            try
            {
                KirieMcpProtocol.ParseQualifiedToolName(bad);
                throw new InvalidOperationException($"Expected {bad} to be rejected.");
            }
            catch (InvalidOperationException error) when (error.Message.StartsWith("invalid qualified tool name", StringComparison.Ordinal))
            {
            }
        }
    }

    private static void TestsDefaultBundledToolExposure()
    {
        foreach (var tool in new[] { "computer_observe", "computer_act", "computer_verify", "terminal_exec" })
            AssertEqual("direct", KirieMcpToolExposure.DefaultBundledToolExposure(tool), $"bundled {tool} direct");
        foreach (var tool in new[] { "desktop_click", "desktop_observe", "pty_create", "workflow_run_tests", "terminal_history", "terminal_get_state" })
            AssertEqual("disabled", KirieMcpToolExposure.DefaultBundledToolExposure(tool), $"bundled {tool} disabled");
    }

    private static void TestsExposurePolicy()
    {
        AssertEqual("router-only", KirieMcpToolExposure.ExposureOf("airi-terminal", "terminal_exec", null, false, false), "bundled exec without nonce is router-only");
        AssertEqual("direct", KirieMcpToolExposure.ExposureOf("airi-terminal", "terminal_exec", null, true, false), "bundled exec with terminal nonce is direct");
        AssertEqual("router-only", KirieMcpToolExposure.ExposureOf("airi-terminal", "computer_act", null, true, false), "terminal nonce does not cover computer use");
        AssertEqual("direct", KirieMcpToolExposure.ExposureOf("airi-terminal", "computer_act", null, false, true), "computer use nonce covers bundled tools");
        AssertEqual("router-only", KirieMcpToolExposure.ExposureOf("airi-terminal", "computer_act", null, false, false), "bundled act without nonce is router-only");
        AssertEqual("disabled", KirieMcpToolExposure.ExposureOf("airi-terminal", "desktop_click", "direct", true, true), "host-owned disabled stays disabled");
        AssertEqual("router-only", KirieMcpToolExposure.ExposureOf("airi-terminal", "computer_act", "router-only", true, true), "user override to router-only is honored");
        AssertEqual("router-only", KirieMcpToolExposure.ExposureOf("external", "terminal_exec", null, false, false), "external server is router-only");
        AssertEqual("disabled", KirieMcpToolExposure.ExposureOf("external", "terminal_exec", "disabled", false, false), "external server can be turned off");
        AssertEqual("router-only", KirieMcpToolExposure.ExposureOf("external", "search", "direct", false, false), "external server cannot mark itself direct");
        AssertEqual("disabled", KirieMcpToolExposure.DefaultExposureOf("airi-terminal", "terminal_history"), "bundled default disabled");
        AssertEqual("router-only", KirieMcpToolExposure.DefaultExposureOf("external", "search"), "external default router-only");
    }

    private static void TestsConfigParser()
    {
        var stdio = KirieMcpConfigParser.ParseConfigText("""{"mcpServers":{"fs":{"command":"node","args":["s.mjs"],"env":{"A":"1"},"cwd":"/tmp"}}}""");
        AssertEqual("node", stdio.Servers["fs"].Command, "stdio command");
        AssertEqual("s.mjs", string.Join(',', stdio.Servers["fs"].Args), "stdio args");
        AssertEqual("1", stdio.Servers["fs"].Env["A"], "stdio env");
        AssertEqual(false, stdio.Servers["fs"].IsHttp, "stdio is not http");
        AssertEqual(true, stdio.Servers["fs"].Enabled, "server enabled by default");

        var http = KirieMcpConfigParser.ParseConfigText("""{"mcpServers":{"remote":{"url":"https://example.com/mcp","headers":{"Authorization":"Bearer x"},"enabled":false}}}""");
        AssertEqual(true, http.Servers["remote"].IsHttp, "http is http");
        AssertEqual(false, http.Servers["remote"].Enabled, "http disabled honored");
        AssertEqual("Bearer x", http.Servers["remote"].Headers!["Authorization"], "http headers");

        AssertEqual(true, KirieMcpConfigParser.IsHttpUrl("http://127.0.0.1:6121/ws"), "loopback http url");
        AssertEqual(false, KirieMcpConfigParser.IsHttpUrl("file:///etc/passwd"), "file url rejected");
        AssertEqual(false, KirieMcpConfigParser.IsHttpUrl("not a url"), "junk url rejected");

        var withFlags = KirieMcpConfigParser.ParseConfigText("""{"terminalEnabled":true,"toolExposure":{"a::b":"direct"},"mcpServers":{}}""");
        AssertEqual(true, withFlags.TerminalEnabled, "terminal flag");
        AssertEqual("direct", withFlags.ToolExposure["a::b"], "exposure override");

        foreach (var (bad, label) in new (string, string)[]
        {
            ("{oops", "broken json"),
            ("[]", "shapeless root"),
            ("""{"mcpServers":{}}""".Replace("\"mcpServers\"", "\"servers\""), "missing mcpServers"),
            ("""{"mcpServers":{"fs":{"command":""}},"extra":1}""", "unknown root field"),
            ("""{"mcpServers":{"fs":{"command":"","frost":1}}}""", "unknown server field"),
            ("""{"mcpServers":{"fs":{"command":""}}}""", "empty command"),
            ("""{"mcpServers":{"remote":{"url":"file:///x"}}}""", "non-http url"),
            ("""{"mcpServers":{"remote":{"url":"https://example.com","headers":{"A":1}}}}""", "non-string header"),
            ("""{"toolExposure":{"a::b":"sometimes"},"mcpServers":{}}""", "bad exposure mode"),
            ("""{"mcpServers":{"fs":{"command":"x","enabled":"yes"}}}""", "non-boolean enabled"),
        })
        {
            try
            {
                KirieMcpConfigParser.ParseConfigText(bad);
                throw new InvalidOperationException($"Expected {label} to be rejected.");
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    private static void TestsNormalizeCallToolResult()
    {
        var normalized = KirieMcpProtocol.NormalizeCallToolResult(new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hi" }),
            ["structuredContent"] = new JsonObject { ["status"] = "executed" },
            ["isError"] = false,
            ["toolResult"] = 42L,
            ["rogue"] = "dropped",
        });
        AssertEqual(true, normalized["content"] is JsonArray, "content kept");
        AssertEqual("executed", normalized["structuredContent"]!["status"]!.GetValue<string>(), "structured kept");
        AssertEqual(false, normalized["isError"]!.GetValue<bool>(), "isError kept");
        AssertEqual(42L, normalized["toolResult"]!.GetValue<long>(), "toolResult kept");
        AssertEqual(true, normalized["rogue"] is null, "unknown field dropped");

        var failed = KirieMcpProtocol.FailedBeforeDispatchResult("mcp server is not running: ghost");
        AssertEqual("failed_before_dispatch", failed["dispatchOutcome"]!.GetValue<string>(), "failed dispatch outcome");
        AssertEqual(true, failed["isError"]!.GetValue<bool>(), "failed dispatch is error");
        AssertEqual("mcp server is not running: ghost", failed["content"]![0]!["text"]!.GetValue<string>(), "failed dispatch message");
    }

    private static void TestsPagedToolCollection()
    {
        var seen = new List<string?>();
        var tools = KirieMcpProtocol.CollectPagedToolsAsync((cursor, _) =>
        {
            seen.Add(cursor);
            return cursor is null
                ? Task.FromResult<(List<JsonObject>, string?)>((FakeMcpConnection.Tools("first"), "page-two"))
                : Task.FromResult<(List<JsonObject>, string?)>((FakeMcpConnection.Tools("second"), null));
        }, CancellationToken.None).GetAwaiter().GetResult();
        AssertEqual("first,second", string.Join(',', tools.Select(tool => tool["name"]!.GetValue<string>())), "all pages collected");
        AssertEqual(",page-two", string.Join(',', seen.Select(cursor => cursor ?? string.Empty)), "cursors walked in order");
    }

    private static JsonObject ValidSnapshot()
    {
        return new JsonObject
        {
            ["protocol"] = "airi-terminal-approval/1",
            ["preparedId"] = "prepared-a",
            ["requestId"] = "request-a",
            ["toolCallId"] = "call-a",
            ["command"] = "Write-Output hi",
            ["shell"] = "fixture-shell",
            ["argv"] = new JsonArray("--command", "Write-Output hi"),
            ["effectiveCwd"] = "/fixture",
            ["cwdSource"] = "runner-state",
            ["timeoutMs"] = 1000L,
            ["executorPid"] = 101L,
            ["executorPlatform"] = "fixture",
            ["executorCwd"] = "/fixture",
            ["detached"] = false,
            ["windowsHide"] = true,
        };
    }

    private static void TestsPreparedTerminalValidation()
    {
        AssertEqual<string?>(null, KirieMcpTerminalApproval.ValidatePreparedTerminal(ValidSnapshot()), "valid snapshot binds");
        AssertEqual(true, KirieMcpTerminalApproval.ValidatePreparedTerminal(null) is not null, "missing snapshot rejected");
        var wrongProtocol = ValidSnapshot();
        wrongProtocol["protocol"] = "other/9";
        AssertEqual(true, KirieMcpTerminalApproval.ValidatePreparedTerminal(wrongProtocol) is not null, "wrong protocol rejected");
        var missingPid = ValidSnapshot();
        missingPid.Remove("executorPid");
        AssertEqual(true, KirieMcpTerminalApproval.ValidatePreparedTerminal(missingPid) is not null, "missing executor pid rejected");
        var badTimeout = ValidSnapshot();
        badTimeout["timeoutMs"] = 0L;
        AssertEqual(true, KirieMcpTerminalApproval.ValidatePreparedTerminal(badTimeout) is not null, "zero timeout rejected");
    }

    private static void TestsNoticeValidation()
    {
        var notice = new JsonObject
        {
            ["actionId"] = "action-a",
            ["requestId"] = "request-a",
            ["sessionId"] = "session-a",
            ["turnId"] = "turn-a",
            ["toolCallId"] = "call-a",
            ["status"] = "executed",
            ["command"] = "Write-Output hi",
            ["effectiveCwd"] = "/fixture",
        };
        AssertEqual<string?>(null, KirieMcpTerminalApproval.ValidateNoticeMatches(
            "action-a", "request-a", "session-a", "turn-a", "call-a", "Write-Output hi", "/fixture", notice), "matching notice binds");
        var wrong = (JsonObject)notice.DeepClone();
        wrong["command"] = "rm -rf /";
        AssertEqual(true, KirieMcpTerminalApproval.ValidateNoticeMatches(
            "action-a", "request-a", "session-a", "turn-a", "call-a", "Write-Output hi", "/fixture", wrong) is not null, "mismatched command rejected");
        var unknown = (JsonObject)notice.DeepClone();
        unknown["status"] = "vibing";
        AssertEqual(true, KirieMcpTerminalApproval.ValidateNoticeMatches(
            "action-a", "request-a", "session-a", "turn-a", "call-a", "Write-Output hi", "/fixture", unknown) is not null, "unknown status rejected");
    }

    private static void TestsTurboGuidanceAndPreparation()
    {
        AssertEqual(
            "The Terminal result is unknown. Check current state before repeating any operation with the same effects.",
            KirieMcpProtocol.TurboGuidance("unknown", false, true), "unknown guidance");
        AssertEqual(
            "The Terminal command was refused before dispatch. No command ran.",
            KirieMcpProtocol.TurboGuidance("failed", true, true), "refused guidance");
        AssertEqual(
            "The Terminal command failed. Earlier effects can remain. Check current state before retrying.",
            KirieMcpProtocol.TurboGuidance("failed", false, true), "failed guidance");
        AssertEqual(
            "The Terminal command did not run.",
            KirieMcpProtocol.TurboGuidance("cancelled", false, true), "cancelled guidance");
        AssertEqual(
            "The Terminal command did not run.",
            KirieMcpProtocol.TurboGuidance("expired", false, true), "expired guidance");
        AssertEqual<string?>(null, KirieMcpProtocol.TurboGuidance("executed", false, false), "executed carries no guidance");
        AssertEqual(true, KirieMcpProtocol.PreparationText.Contains("preparation only"), "preparation text confirms preparation only");

        var preparation = KirieMcpTerminalApproval.PreparationRequiredResult();
        AssertEqual("approval_required", preparation.StructuredContent!["status"]!.GetValue<string>(), "preparation status");
        AssertEqual("manual", preparation.StructuredContent!["approval"]!.GetValue<string>(), "preparation approval");
        AssertEqual(false, preparation.IsError, "preparation is not an error");
        AssertEqual<string?>(null, preparation.DispatchOutcome, "preparation dispatches nothing");
        AssertEqual(true, preparation.Content![0]!["text"]!.GetValue<string>().Contains("was not dispatched"), "preparation says nothing ran");
    }

    private static void TestsTerminalExecDescription()
    {
        var augmented = KirieMcpProtocol.AugmentTerminalExecDescription("Configured Shell executable: fixture-shell.");
        AssertEqual(true, augmented.Contains("Configured Shell executable: fixture-shell."), "server line kept");
        AssertEqual(true, augmented.Contains("The bundled MCP includes AUV desktop observation and input."), "bundled scope appended");
        AssertEqual(true, augmented.Contains("Verify the requested outcome before reporting completion."), "verification appended");
        AssertEqual(true, KirieMcpProtocol.AugmentTerminalExecDescription(null).Contains("local Shell"), "missing description falls back");
    }

    private static void TestsManagerLifecycle()
    {
        var dir = TempDir();
        try
        {
            var alpha = new FakeMcpConnection();
            var beta = new FakeMcpConnection();
            using var manager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection> { ["alpha"] = alpha, ["beta"] = beta });
            manager.WriteConfigTextAsync("""{"mcpServers":{"beta":{"command":"fake"},"alpha":{"command":"fake"},"off":{"command":"fake","enabled":false}}}""").GetAwaiter().GetResult();
            var applied = manager.ApplyAndRestartAsync().GetAwaiter().GetResult();
            AssertEqual("beta,alpha", string.Join(',', applied.Started.OrderBy(name => name, StringComparer.Ordinal)), "both servers started");
            AssertEqual("off", string.Join(',', applied.Skipped.Select(skip => skip.Name)), "disabled server skipped");
            AssertEqual(0, applied.Failed.Count, "no failures");
            AssertEqual(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar + "mcp.json", applied.Path, "config path");

            var status = manager.GetRuntimeStatus();
            AssertEqual("alpha,beta,off", string.Join(',', status.Servers.Select(server => server.Name)), "status sorted by name");
            AssertEqual("running", status.Servers[0].State, "running state");
            AssertEqual("stopped", status.Servers[2].State, "skipped state is stopped");
            AssertEqual("stdio", status.Servers[0].Transport, "stdio transport");
            AssertEqual(101, status.Servers[0].Pid, "server pid");

            manager.StopAllAsync().GetAwaiter().GetResult();
            AssertEqual(1, alpha.Closes, "alpha closed");
            AssertEqual(1, beta.Closes, "beta closed");
            AssertEqual("stopped", manager.GetRuntimeStatus().Servers[0].State, "stopped after close");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsManagerCallTool()
    {
        var dir = TempDir();
        try
        {
            var fake = new FakeMcpConnection
            {
                OnCall = (_, _) => Task.FromResult(new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "done" }),
                    ["structuredContent"] = new JsonObject { ["value"] = 42L },
                    ["rogue"] = "dropped",
                }),
            };
            using var manager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection> { ["memory"] = fake });
            manager.WriteConfigTextAsync("""{"mcpServers":{"memory":{"command":"fake"}}}""").GetAwaiter().GetResult();
            manager.ApplyAndRestartAsync().GetAwaiter().GetResult();

            var ok = manager.CallToolAsync("memory::read", new JsonObject { ["key"] = "k" }).GetAwaiter().GetResult();
            AssertEqual(false, ok.IsError, "call is not an error");
            AssertEqual("response_received", ok.DispatchOutcome, "call dispatch outcome");
            AssertEqual("done", ok.Content![0]!["text"]!.GetValue<string>(), "call content");
            AssertEqual(42L, ok.StructuredContent!["value"]!.GetValue<long>(), "call structured content");
            AssertEqual("read", fake.Calls[0].Tool, "exact tool name dispatched");
            AssertEqual("k", fake.Calls[0].Args["key"]!.GetValue<string>(), "arguments dispatched");

            var unknown = manager.CallToolAsync("ghost::read", null).GetAwaiter().GetResult();
            AssertEqual(true, unknown.IsError, "unknown server is an error");
            AssertEqual("failed_before_dispatch", unknown.DispatchOutcome, "unknown server never dispatched");
            AssertEqual(1, fake.Calls.Count, "unknown server made no call");

            var invalid = manager.CallToolAsync("nope", null).GetAwaiter().GetResult();
            AssertEqual("failed_before_dispatch", invalid.DispatchOutcome, "invalid name never dispatched");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsManagerApprovalRequired()
    {
        var dir = TempDir();
        try
        {
            var trusted = new FakeMcpConnection
            {
                OnCall = (tool, _) => Task.FromResult(tool == "terminal_exec"
                    ? new JsonObject { ["content"] = new JsonArray(), ["structuredContent"] = new JsonObject { ["status"] = "approval_required" } }
                    : new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "listed" }) }),
            };
            trusted.Pages = (_, _) => Task.FromResult<(List<JsonObject>, string?)>((FakeMcpConnection.Tools("terminal_exec"), null));
            using var manager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection> { ["airi-terminal"] = trusted });
            manager.WriteConfigTextAsync("""{"mcpServers":{"airi-terminal":{"command":"fake","env":{"AIRI_TRUSTED_TERMINAL":"1","AIRI_TRUSTED_COMPUTER_USE":"1"}}}}""").GetAwaiter().GetResult();
            manager.ApplyAndRestartAsync().GetAwaiter().GetResult();

            var preparation = manager.CallToolAsync("airi-terminal::terminal_exec", new JsonObject { ["command"] = "hi" }).GetAwaiter().GetResult();
            AssertEqual("approval_required", preparation.StructuredContent!["status"]!.GetValue<string>(), "approval required status");
            AssertEqual("manual", preparation.StructuredContent!["approval"]!.GetValue<string>(), "manual approval");
            AssertEqual(false, preparation.IsError, "preparation is not an error");

            // The Host policy still hides the bundled low-level tools, even on a trusted server.
            var descriptors = manager.ListToolsAsync().GetAwaiter().GetResult();
            AssertEqual("airi-terminal::terminal_exec", descriptors[0].Name, "trusted exec listed");
            AssertEqual("direct", descriptors[0].Exposure, "trusted exec direct with nonce");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsManagerDiscoveryFailures()
    {
        var dir = TempDir();
        try
        {
            var good = new FakeMcpConnection();
            good.Pages = (_, _) => Task.FromResult<(List<JsonObject>, string?)>((FakeMcpConnection.Tools("read"), null));
            var bad = new FakeMcpConnection();
            bad.Pages = (_, _) => throw new InvalidOperationException("Fixture connection unavailable.");
            using var manager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection> { ["good"] = good, ["bad"] = bad });
            manager.WriteConfigTextAsync("""{"mcpServers":{"good":{"command":"fake"},"bad":{"command":"fake"}}}""").GetAwaiter().GetResult();
            manager.ApplyAndRestartAsync().GetAwaiter().GetResult();

            try
            {
                manager.ListToolsAsync().GetAwaiter().GetResult();
                throw new InvalidOperationException("Expected discovery to reject.");
            }
            catch (AggregateException error) when (error.Message.Contains("MCP server \"bad\": Fixture connection unavailable.", StringComparison.Ordinal))
            {
            }

            AssertEqual("error", manager.GetRuntimeStatus().Servers.First(server => server.Name == "bad").State, "failed server marked error");

            var exact = manager.ListToolsAsync("good::read").GetAwaiter().GetResult();
            AssertEqual("good::read", string.Join(',', exact.Select(tool => tool.Name)), "exact tool from the named server");
            AssertEqual("read", exact[0].ToolName, "exact tool short name");
            AssertEqual("router-only", exact[0].Exposure, "external tool router-only");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsManagerConfigText()
    {
        var dir = TempDir();
        try
        {
            using var manager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection>());
            var written = manager.WriteConfigTextAsync("""{"mcpServers":{"fs":{"command":"node","enabled":false}}}""").GetAwaiter().GetResult();
            AssertEqual(true, written.Text.EndsWith("\n", StringComparison.Ordinal), "config text ends with newline");
            var read = manager.ReadConfigTextAsync().GetAwaiter().GetResult();
            AssertEqual(written.Text, read.Text, "config text round-trips");
            AssertEqual(written.Path, read.Path, "config path round-trips");
            try
            {
                manager.WriteConfigTextAsync("""{"mcpServers":{"fs":{"command":""}}}""").GetAwaiter().GetResult();
                throw new InvalidOperationException("Expected invalid config to be rejected.");
            }
            catch (InvalidDataException)
            {
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsManagerTestServer()
    {
        var dir = TempDir();
        try
        {
            var listing = new FakeMcpConnection();
            listing.Pages = (_, _) => Task.FromResult<(List<JsonObject>, string?)>((FakeMcpConnection.Tools("read", "write"), null));
            using var manager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection> { ["ok"] = listing });
            var passed = manager.TestServerAsync("ok", new KirieMcpServerConfig { Command = "fake" }).GetAwaiter().GetResult();
            AssertEqual(true, passed.Ok, "test server ok");
            AssertEqual("read,write", string.Join(',', passed.Tools!), "test server tools");
            AssertEqual(1, listing.Closes, "test connection closed");

            using var failing = ManagerFor(dir, new Dictionary<string, FakeMcpConnection>());
            var failed = failing.TestServerAsync("ghost", new KirieMcpServerConfig { Command = "fake" }).GetAwaiter().GetResult();
            AssertEqual(false, failed.Ok, "test server fails closed");
            AssertEqual(true, failed.Error!.Contains("no fake for ghost", StringComparison.Ordinal), "test server error");

            var noisy = new FakeMcpConnection { Stderr = "boom\n" };
            noisy.Pages = (_, _) => throw new InvalidOperationException("list failed");
            using var noisyManager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection> { ["noisy"] = noisy });
            var noisyResult = noisyManager.TestServerAsync("noisy", new KirieMcpServerConfig { Command = "fake" }).GetAwaiter().GetResult();
            AssertEqual(false, noisyResult.Ok, "noisy test fails");
            AssertEqual(true, noisyResult.Error!.Contains("boom", StringComparison.Ordinal), "stderr tail kept on failure");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsManagerBundledStateReaders()
    {
        var dir = TempDir();
        try
        {
            var terminal = new FakeMcpConnection
            {
                OnCall = (tool, _) => Task.FromResult(tool switch
                {
                    "terminal_get_state" => new JsonObject
                    {
                        ["structuredContent"] = new JsonObject
                        {
                            ["terminalState"] = new JsonObject { ["effectiveCwd"] = "/work/app" },
                        },
                    },
                    "desktop_get_state" => new JsonObject
                    {
                        ["structuredContent"] = new JsonObject
                        {
                            ["runState"] = new JsonObject
                            {
                                ["foregroundContext"] = new JsonObject { ["available"] = true, ["appName"] = "Notes", ["windowTitle"] = "Notes" },
                                ["lastGroundingSnapshot"] = new JsonObject
                                {
                                    ["snapshotId"] = "snapshot-1",
                                    ["targetCandidates"] = new JsonArray(new JsonObject { ["id"] = "candidate-1", ["label"] = "Save" }),
                                },
                            },
                        },
                    },
                    _ => new JsonObject(),
                }),
            };
            using var manager = ManagerFor(dir, new Dictionary<string, FakeMcpConnection> { ["airi-terminal"] = terminal });
            manager.WriteConfigTextAsync("""{"mcpServers":{"airi-terminal":{"command":"fake"}}}""").GetAwaiter().GetResult();
            manager.ApplyAndRestartAsync().GetAwaiter().GetResult();

            AssertEqual("/work/app", manager.ReadBundledTerminalCwdAsync().GetAwaiter().GetResult(), "bundled terminal cwd");
            var foreground = manager.ReadBundledForegroundAsync().GetAwaiter().GetResult();
            AssertEqual("Notes", foreground!.Value.AppName, "bundled foreground app");
            var candidate = manager.ReadGroundingCandidateAsync("candidate-1").GetAwaiter().GetResult();
            AssertEqual("Save", candidate!.Value.Label, "grounding label");
            AssertEqual("snapshot-1", candidate!.Value.SnapshotId, "grounding snapshot");
            AssertEqual(true, manager.ReadGroundingCandidateAsync("missing").GetAwaiter().GetResult() is null, "missing grounding candidate");

            using var empty = ManagerFor(dir, new Dictionary<string, FakeMcpConnection>());
            AssertEqual<string?>(null, empty.ReadBundledTerminalCwdAsync().GetAwaiter().GetResult(), "no terminal server means no cwd");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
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
}
