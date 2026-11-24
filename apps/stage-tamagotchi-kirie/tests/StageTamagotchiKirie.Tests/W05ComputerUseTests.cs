/// <summary>
/// Computer-use agent runtime tests (W05). Port coverage of Electron's
/// <c>computer-use/*.test.ts</c>: classifier, action manager, auto policy,
/// auto review, runtime gating, service approvals, and event ids.
///
/// The coordinator wires <see cref="RunAll"/> into
/// <c>tests/StageTamagotchiKirie.Tests/Program.cs</c> (that file is
/// read-only here). Pure .NET only: no Godot engine calls.
/// </summary>
internal static class W05ComputerUseTests
{
    public static void RunAll()
    {
        TestsClassifier();
        TestsAttribution();
        TestsActionManager();
        TestsGrants();
        TestsTerminalActions();
        TestsAutoPolicy();
        TestsAutoReview();
        TestsRuntimeGating();
        TestsRuntimeExecution();
        TestsReadImage();
        TestsServiceApprovals();
        TestsEventIds();
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"W05 assert failed ({message}): expected <{expected}>, got <{actual}>.");
        }
    }

    private static void AssertThrows<TError>(Action work, string contains, string message) where TError : Exception
    {
        try
        {
            work();
        }
        catch (TError error)
        {
            AssertEqual(true, error.Message.Contains(contains, StringComparison.Ordinal), message + " (message)");
            return;
        }

        throw new InvalidOperationException($"W05 assert failed ({message}): expected {typeof(TError).Name} containing <{contains}>.");
    }

    // -- Classifier ---------------------------------------------------------

    private static void TestsClassifier()
    {
        AssertEqual(AuvCommandCategory.ReadOnly, ComputerUseClassifier.Classify(["invoke", "window.list"]).Category, "read-only command");
        AssertEqual(AuvCommandCategory.Mutating, ComputerUseClassifier.Classify(["invoke", "input.clickPoint", "--target", "app:x"]).Category, "mutating command");
        AssertEqual(AuvCommandCategory.Unknown, ComputerUseClassifier.Classify(["serve", "--help"]).Category, "non-invoke root");
        AssertEqual(AuvCommandCategory.Unknown, ComputerUseClassifier.Classify(["invoke", "scan.frame"]).Category, "unadmitted command");
        AssertEqual(AuvCommandCategory.Unknown, ComputerUseClassifier.Classify(["invoke", "screen.findText", "OK"]).Category, "unrecognized command");
        AssertEqual(AuvCommandCategory.Unknown, ComputerUseClassifier.Classify(null).Category, "null argv");
        AssertEqual(AuvCommandCategory.Unknown, ComputerUseClassifier.Classify([]).Category, "empty argv");

        var help = ComputerUseClassifier.Classify(["invoke", "--help"]);
        AssertEqual(true, help.IsHelp && help.Category == AuvCommandCategory.ReadOnly, "invoke help");
        var subHelp = ComputerUseClassifier.Classify(["invoke", "input.clickPoint", "--help"]);
        AssertEqual(true, subHelp.IsHelp && subHelp.Category == AuvCommandCategory.ReadOnly, "subcommand help");
        AssertEqual("input.clickPoint", subHelp.Command, "subcommand help name");
        var rootHelp = ComputerUseClassifier.Classify(["--help"]);
        AssertEqual(true, rootHelp.IsHelp, "root help");
        var bare = ComputerUseClassifier.Classify(["invoke"]);
        AssertEqual(true, bare.IsHelp && bare.Category == AuvCommandCategory.ReadOnly, "bare invoke");
        var helpTarget = ComputerUseClassifier.Classify(["invoke", "help", "window.list"]);
        AssertEqual(true, helpTarget.IsHelp && helpTarget.Category == AuvCommandCategory.ReadOnly, "invoke help target");
        var helpUnadmitted = ComputerUseClassifier.Classify(["invoke", "help", "scan.frame"]);
        AssertEqual(AuvCommandCategory.Unknown, helpUnadmitted.Category, "help for unadmitted command");

        var managed = ComputerUseClassifier.Classify(["invoke", "window.list", "--store-root", "elsewhere"]);
        AssertEqual(AuvCommandCategory.Unknown, managed.Category, "managed flag rejected");
        AssertEqual(false, managed.IsHelp, "managed flag is not help");
        var credential = ComputerUseClassifier.Classify(["invoke", "window.list", "--credential-stdin"]);
        AssertEqual(AuvCommandCategory.Unknown, credential.Category, "credential flag rejected");
        var device = ComputerUseClassifier.Classify(["invoke", "app.activate", "--device=other"]);
        AssertEqual(AuvCommandCategory.Unknown, device.Category, "device flag rejected");

        var afterDelimiter = ComputerUseClassifier.Classify(["invoke", "window.list", "--", "--help"]);
        AssertEqual(false, afterDelimiter.IsHelp, "flag after delimiter is positional");
        AssertEqual(AuvCommandCategory.ReadOnly, afterDelimiter.Category, "positional help text is read-only");
    }

    // -- Attribution --------------------------------------------------------

    private static void TestsAttribution()
    {
        var attribution = ComputerUseAttributionValidation.Validate(" session ", "turn-1", "call-1", 7);
        AssertEqual("session", attribution.SessionId, "session trimmed");
        AssertEqual("turn-1", attribution.TurnId, "turn kept");
        AssertEqual(7, attribution.SenderId, "sender kept");
        var minimal = ComputerUseAttributionValidation.Validate("s", null, null, null);
        AssertEqual(null, minimal.TurnId, "optional turn");
        AssertThrows<InvalidOperationException>(() => ComputerUseAttributionValidation.Validate("  ", "t", "c", 1), "sessionId", "blank session refused");
        AssertThrows<InvalidOperationException>(() => ComputerUseAttributionValidation.Validate("s\0x", "t", "c", 1), "sessionId", "NUL session refused");
        AssertThrows<InvalidOperationException>(() => ComputerUseAttributionValidation.Validate("s", " ", "c", 1), "turnId", "blank turn refused");
        AssertThrows<InvalidOperationException>(() => ComputerUseAttributionValidation.Validate(null, null, null, null), "sessionId", "missing attribution refused");
    }

    // -- Action manager ------------------------------------------------------

    private static ComputerUseAttribution Attribution7(string session = "session-a", string? turn = "turn-a", string? call = "call-a")
    {
        return new ComputerUseAttribution(session, turn, call, 7);
    }

    private static void TestsActionManager()
    {
        var actions = new ComputerUsePendingActionManager();
        var argv = new List<string> { "invoke", "app.activate", "fixture-app" }.AsReadOnly();
        var created = actions.CreatePendingAction(Attribution7(), argv);
        AssertEqual(ComputerUseActionStatus.Pending, created.Status, "created pending");
        AssertEqual("app.activate", created.Command, "command resolved");
        AssertEqual("fixture-app", created.Target, "target extracted");

        AssertThrows<InvalidOperationException>(() => actions.CreatePendingAction(Attribution7(), ["invoke", "window.list"]), "Only mutating", "read-only needs no approval");
        AssertThrows<InvalidOperationException>(() => actions.CreatePendingAction(new ComputerUseAttribution("s", null, "c", 7), argv), "turn", "approval needs a turn");

        AssertThrows<InvalidOperationException>(() => actions.Consume(created.Id, argv, Attribution7()), "not been approved", "consume before approval");
        actions.Approve(created.Id);
        AssertEqual(ComputerUseActionStatus.Approved, actions.Get(created.Id)!.Status, "approved");
        var consumed = actions.Consume(created.Id, argv, Attribution7());
        AssertEqual(ComputerUseActionStatus.Consumed, consumed.Status, "consumed");
        AssertThrows<InvalidOperationException>(() => actions.Consume(created.Id, argv, Attribution7()), "already been consumed", "replay rejected");

        actions.Settle(created.Id, "success", ComputerUseExecutionState.Executed, 0, null);
        var settled = actions.Get(created.Id)!;
        AssertEqual("success", settled.Settlement!.Outcome, "settlement outcome");
        AssertEqual(ComputerUseExecutionState.Executed, settled.Settlement.ExecutionState, "settlement state");
        AssertThrows<InvalidOperationException>(() => actions.Settle(created.Id, "success"), "must be consumed", "double settle rejected");

        // Parameter mismatch.
        var second = actions.CreatePendingAction(Attribution7(call: "call-b"), argv);
        actions.Approve(second.Id);
        AssertThrows<InvalidOperationException>(
            () => actions.Consume(second.Id, ["invoke", "app.activate", "other-app"], Attribution7(call: "call-b")),
            "parameter mismatch", "argv mismatch rejected");

        // Attribution mismatch.
        AssertThrows<InvalidOperationException>(
            () => actions.Consume(second.Id, argv, Attribution7(session: "session-b", call: "call-b")),
            "attribution mismatch", "session mismatch rejected");
        AssertThrows<InvalidOperationException>(
            () => actions.Consume(second.Id, argv, new ComputerUseAttribution("session-a", "turn-a", "call-b", 9)),
            "attribution mismatch", "source mismatch rejected");

        // Reject and cancel paths.
        var third = actions.CreatePendingAction(Attribution7(call: "call-c"), argv);
        actions.Reject(third.Id, "no");
        AssertEqual(ComputerUseActionStatus.Rejected, actions.Get(third.Id)!.Status, "rejected");
        AssertThrows<InvalidOperationException>(() => actions.Approve(third.Id), "cannot be approved", "rejected cannot approve");

        var fourth = actions.CreatePendingAction(Attribution7(call: "call-d"), argv);
        actions.Cancel(fourth.Id, "stop");
        AssertEqual(ComputerUseActionStatus.Cancelled, actions.Get(fourth.Id)!.Status, "cancelled");

        // Invocation cancel only touches the turn.
        var turnX = actions.CreatePendingAction(new ComputerUseAttribution("s", "turn-x", "cx", 7), argv);
        var turnY = actions.CreatePendingAction(new ComputerUseAttribution("s", "turn-y", "cy", 7), argv);
        var cancelled = actions.CancelInvocation(new ComputerUseAttribution("s", "turn-x", null, 7), "abort");
        AssertEqual(1, cancelled, "one turn cancelled");
        AssertEqual(ComputerUseActionStatus.Cancelled, actions.Get(turnX.Id)!.Status, "turn-x cancelled");
        AssertEqual(ComputerUseActionStatus.Pending, actions.Get(turnY.Id)!.Status, "turn-y kept");

        // Sender teardown.
        actions.CancelBySender(7);
        AssertEqual(ComputerUseActionStatus.Cancelled, actions.Get(turnY.Id)!.Status, "sender teardown cancels waiting");
        AssertEqual(ComputerUseActionStatus.Consumed, actions.Get(created.Id)!.Status, "committed work keeps settlement");

        // Expiry.
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var expiring = new ComputerUsePendingActionManager(defaultTtlMs: 1000, nowUnixMs: () => now);
        var exp = expiring.CreatePendingAction(Attribution7(call: "exp"), argv);
        now += 2000;
        AssertEqual(ComputerUseActionStatus.Expired, expiring.Get(exp.Id)!.Status, "expired");
        AssertThrows<InvalidOperationException>(() => expiring.Approve(exp.Id), "has expired", "expired cannot approve");

        // Shutdown invalidates everything waiting.
        var shutdown = new ComputerUsePendingActionManager();
        var waiting = shutdown.CreatePendingAction(Attribution7(call: "w"), argv);
        shutdown.Approve(waiting.Id);
        shutdown.InvalidateAll();
        AssertEqual(ComputerUseActionStatus.Cancelled, shutdown.Get(waiting.Id)!.Status, "shutdown cancels waiting");

        // Target extraction and preconditions.
        AssertEqual("app:x", ComputerUsePendingActionManager.ExtractTarget(["invoke", "input.typeText", "--target", "app:x"]), "target flag");
        AssertEqual("app:y", ComputerUsePendingActionManager.ExtractTarget(["invoke", "app.activate", "app:y"]), "activate target");
        AssertEqual(null, ComputerUsePendingActionManager.ExtractTarget(["invoke", "app.activate"]), "missing target");
        AssertThrows<InvalidOperationException>(
            () => ComputerUsePendingActionManager.VerifyExecutionPreconditions("input.clickPoint", ["invoke", "input.clickPoint"]),
            "unbound", "unbound input rejected");
        AssertThrows<InvalidOperationException>(
            () => ComputerUsePendingActionManager.VerifyExecutionPreconditions("input.clickPoint", ["invoke", "input.clickPoint", "--target", "app:x"]),
            "not enabled", "bound input still closed");
        AssertEqual("app:notes", ComputerUsePendingActionManager.VerifyExecutionPreconditions("app.activate", ["invoke", "app.activate", "app:notes"]), "non-input target");
    }

    private static void TestsGrants()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var actions = new ComputerUsePendingActionManager(autoGrantTtlMs: 1000, nowUnixMs: () => now);
        AssertEqual(ComputerUseApprovalMode.Ask, actions.GrantMode(ComputerUseLane.ComputerUse, "s", 1), "default ask");

        AssertThrows<InvalidOperationException>(() => actions.SetGrant(ComputerUseLane.Terminal, "s", 1, ComputerUseApprovalMode.Auto), "workspace", "command auto needs workspace");
        AssertThrows<InvalidOperationException>(() => actions.SetGrant(ComputerUseLane.ComputerUse, "s", 1, ComputerUseApprovalMode.Auto), "frozen application", "computer auto needs app");

        actions.SetGrant(ComputerUseLane.ComputerUse, "s", 1, ComputerUseApprovalMode.Auto, frozenAppName: " Notes ");
        AssertEqual(ComputerUseApprovalMode.Auto, actions.GrantMode(ComputerUseLane.ComputerUse, "s", 1), "auto stored");
        var grant = actions.GetAutoGrant(ComputerUseLane.ComputerUse, "s", 1)!;
        AssertEqual("Notes", grant.FrozenAppName, "frozen app trimmed");
        AssertEqual(null, grant.WorkspaceRoot, "no workspace for computer use");
        now += 2000;
        AssertEqual(ComputerUseApprovalMode.Ask, actions.GrantMode(ComputerUseLane.ComputerUse, "s", 1), "auto expires to ask");
        AssertEqual(null, actions.GetAutoGrant(ComputerUseLane.ComputerUse, "s", 1), "expired grant has no signal");

        actions.SetGrant(ComputerUseLane.Terminal, "s", 1, ComputerUseApprovalMode.Full);
        AssertEqual(true, actions.HasFullGrant(ComputerUseLane.Terminal, "s", 1, out _), "full signal present");
        AssertEqual(false, actions.HasFullGrant(ComputerUseLane.ComputerUse, "s", 1, out _), "other lane has no signal");
        actions.SetTurbo(ComputerUseLane.Terminal, "s", 1, false);
        AssertEqual(ComputerUseApprovalMode.Ask, actions.GrantMode(ComputerUseLane.Terminal, "s", 1), "turbo off returns to ask");

        // Review memory with eviction past the cap.
        actions.SetGrant(ComputerUseLane.ComputerUse, "s", 1, ComputerUseApprovalMode.Auto, frozenAppName: "Notes");
        for (var i = 0; i < ComputerUsePendingActionManager.AutoReviewCacheMax + 10; i++)
        {
            actions.RememberReview(ComputerUseLane.ComputerUse, "s", 1, "card-" + i, "allow");
        }

        AssertEqual(null, actions.CachedReview(ComputerUseLane.ComputerUse, "s", 1, "card-0"), "oldest review evicted");
        AssertEqual("allow", actions.CachedReview(ComputerUseLane.ComputerUse, "s", 1, "card-" + (ComputerUsePendingActionManager.AutoReviewCacheMax + 9)), "newest review kept");
    }

    private static void TestsTerminalActions()
    {
        var actions = new ComputerUsePendingActionManager();
        var request = actions.RegisterRequest("session-a", "turn-a", "call-a", 5);
        AssertEqual(true, request.Id.StartsWith("req_", StringComparison.Ordinal), "request id shape");

        var cwd = Path.GetTempPath();
        var snapshot = new ComputerUseTerminalSnapshot(request.Id, "call-a", "pwsh", ["-c", "Get-Date"], "Get-Date", null, cwd, null, "win32");
        var bound = actions.CreateTerminalAction(request.Id, new ComputerUseAttribution("session-a", "turn-a", "call-a", 5), "local", snapshot,
            new Dictionary<string, object?> { ["command"] = "Get-Date" });
        AssertEqual("terminal_exec", bound.Command, "terminal command");
        AssertEqual(true, bound.Terminal is not null, "terminal binding");

        var duplicate = actions.CreateTerminalAction(request.Id, new ComputerUseAttribution("session-a", "turn-a", "call-a", 5), "local", snapshot,
            new Dictionary<string, object?> { ["command"] = "Get-Date" });
        AssertEqual(bound.Id, duplicate.Id, "duplicate terminal action returns the original");

        AssertThrows<InvalidOperationException>(() => actions.CreateTerminalAction(request.Id, new ComputerUseAttribution("session-a", "turn-a", "call-a", 5), "other", snapshot,
            new Dictionary<string, object?> { ["command"] = "Get-Date" }), "another immutable operation", "server mismatch rejected");
        AssertThrows<InvalidOperationException>(() => actions.CreateTerminalAction(request.Id, new ComputerUseAttribution("session-a", "turn-a", "call-a", 5), "local", snapshot,
            new Dictionary<string, object?> { ["command"] = "Get-Location" }), "differs from the original", "argument mismatch rejected");
        AssertThrows<InvalidOperationException>(() => actions.CreateTerminalAction(request.Id, new ComputerUseAttribution("session-a", "turn-a", "call-a", 5), "local", snapshot,
            new Dictionary<string, object?> { ["command"] = "Get-Date", ["evil"] = true }), "differs from the original", "extra key rejected");

        AssertThrows<InvalidOperationException>(
            () => actions.ValidateRequest(request.Id, new ComputerUseAttribution("session-b", "turn-a", "call-a", 5)),
            "do not match", "request source mismatch rejected");
        actions.FinishRequest(request.Id, 5);
        var finished = actions.ValidateRequest(request.Id, new ComputerUseAttribution("session-a", "turn-a", "call-a", 5), allowClosed: true);
        AssertEqual(true, finished.Closed, "closed terminal request stays resolvable");
        AssertThrows<InvalidOperationException>(
            () => actions.ValidateRequest(request.Id, new ComputerUseAttribution("session-a", "turn-a", "call-a", 5)),
            "closed to new tool calls", "closed request admits no new tools");
    }

    // -- Auto policy ----------------------------------------------------------

    private static void TestsAutoPolicy()
    {
        AssertEqual(true, ComputerUseAutoPolicy.AppsMatchForAuto(" Notes ", "notes"), "frozen app matches case-insensitively");
        AssertEqual(false, ComputerUseAutoPolicy.AppsMatchForAuto("Notes", "Terminal"), "different app refused");
        AssertEqual(false, ComputerUseAutoPolicy.AppsMatchForAuto(" ", "Notes"), "blank frozen app never matches");

        AssertEqual(true, ComputerUseAutoPolicy.IsAutoGrantForegroundDenied("Windows Terminal", null), "terminal app blocks grant");
        AssertEqual(true, ComputerUseAutoPolicy.IsAutoGrantForegroundDenied("1Password", null), "vault blocks grant");
        AssertEqual(true, ComputerUseAutoPolicy.IsAutoGrantForegroundDenied("Notes", "cmd.exe"), "terminal title blocks grant");
        AssertEqual(false, ComputerUseAutoPolicy.IsAutoGrantForegroundDenied("Notes", "Report - Notes"), "editor allows grant");

        var noContext = new ComputerUseAutoInput("Notes", "wait", "Notes", "t", false, null, null, null);
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(noContext).Outcome, "blind auto refused");
        var wrongApp = new ComputerUseAutoInput("Notes", "wait", "Browser", "t", true, null, null, null);
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(wrongApp).Outcome, "outside frozen scope refused");
        var wait = new ComputerUseAutoInput("Notes", "wait", "Notes", "t", true, null, null, null);
        AssertEqual("allow", ComputerUseAutoPolicy.DecideComputerUseAuto(wait).Outcome, "wait allowed");
        var click = new ComputerUseAutoInput("Notes", "click", "Notes", "t", true, null, null,
            new Dictionary<string, object?> { ["x"] = 10.0, ["y"] = 20.0 });
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(click).Outcome, "coordinate click refused");
        var submitted = new ComputerUseAutoInput("Notes", "type_text", "Notes", "t", true, null, null,
            new Dictionary<string, object?> { ["text"] = "hi", ["pressEnter"] = true });
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(submitted).Outcome, "submitted text refused");
        var scroll = new ComputerUseAutoInput("Notes", "scroll", "Notes", "t", true, null, null, null);
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(scroll).Outcome, "scroll refused");
        var unknown = new ComputerUseAutoInput("Notes", "do_anything", "Notes", "t", true, null, null, null);
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(unknown).Outcome, "unknown action refused");
        var clipboard = new ComputerUseAutoInput("Notes", "clipboard_read_text", "Notes", "t", true, null, null, null);
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(clipboard).Outcome, "clipboard refused");
        var openOther = new ComputerUseAutoInput("Notes", "open_app", "Notes", "t", true, null, null,
            new Dictionary<string, object?> { ["app"] = "Browser" });
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(openOther).Outcome, "opening another app refused");

        var pressKeys = new ComputerUseAutoInput("Notes", "press_keys", "Notes", "Doc - Notes", true, null, null,
            new Dictionary<string, object?> { ["keys"] = new List<object?> { "Control", "c" } });
        var reviewed = ComputerUseAutoPolicy.DecideComputerUseAuto(pressKeys);
        AssertEqual("review", reviewed.Outcome, "keys need review");
        var card = (ComputerUseComputerAutoCard)reviewed.Card!;
        AssertEqual("Control+c", card.TargetName, "keys target");
        AssertEqual("Doc - Notes", card.WindowTitle, "window title on card");
        AssertEqual("desktop", card.ReviewClass, "desktop review class");

        var unnamedClick = new ComputerUseAutoInput("Notes", "desktop_click_target", "Notes", "t", true, " ", "snap-1",
            new Dictionary<string, object?> { ["candidateId"] = "c1" });
        AssertEqual("refuse", ComputerUseAutoPolicy.DecideComputerUseAuto(unnamedClick).Outcome, "unnamed click refused");

        var namedClick = new ComputerUseAutoInput("Notes", "desktop_click_target", "Notes", "t", true, "Save", "snap-1",
            new Dictionary<string, object?> { ["candidateId"] = "c1" });
        var clickReview = ComputerUseAutoPolicy.DecideComputerUseAuto(namedClick);
        AssertEqual("review", clickReview.Outcome, "named click needs review");
        var clickCard = (ComputerUseComputerAutoCard)clickReview.Card!;
        AssertEqual("c1", clickCard.TargetCandidateId, "candidate on card");
        AssertEqual(true, ComputerUseAutoPolicy.GroundingMatchesComputerCard(clickCard, new ComputerUseGroundingSnapshot("snap-1", [("c1", "Save")])), "grounding matches");
        AssertEqual(false, ComputerUseAutoPolicy.GroundingMatchesComputerCard(clickCard, new ComputerUseGroundingSnapshot("snap-2", [("c1", "Save")])), "stale grounding rejected");
        AssertEqual(false, ComputerUseAutoPolicy.GroundingMatchesComputerCard(clickCard, new ComputerUseGroundingSnapshot("snap-1", [("c9", "Save")])), "missing candidate rejected");
        AssertEqual(true, ComputerUseAutoPolicy.GroundingMatchesComputerCard((ComputerUseComputerAutoCard)reviewed.Card!, null), "non-click card needs no grounding");

        AssertEqual(true, ComputerUseAutoPolicy.ForegroundMatchesComputerCard(card, new ComputerUseForegroundContext(true, "notes", "Doc - Notes")), "foreground matches");
        AssertEqual(false, ComputerUseAutoPolicy.ForegroundMatchesComputerCard(card, new ComputerUseForegroundContext(true, "notes", "Other - Notes")), "title drift rejected");
        AssertEqual(false, ComputerUseAutoPolicy.ForegroundMatchesComputerCard(card, new ComputerUseForegroundContext(false, "notes", "Doc - Notes")), "blind context rejected");

        // Command Auto against a real temp workspace (posix platform on test hosts).
        var workspace = Path.Combine(Path.GetTempPath(), "w05-auto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            ComputerUseTerminalSnapshot snap(string command) =>
                new("req-x", "call-x", "sh", ["-c", command], command, null, workspace, null, "linux");
            AssertEqual("allow", ComputerUseAutoPolicy.DecideCommandAuto(snap("pwd"), workspace).Outcome, "pwd allowed");
            AssertEqual("allow", ComputerUseAutoPolicy.DecideCommandAuto(snap("git log"), workspace).Outcome, "git log allowed");
            AssertEqual("refuse", ComputerUseAutoPolicy.DecideCommandAuto(snap("ls ~/.ssh"), workspace).Outcome, "secret path refused");
            AssertEqual("refuse", ComputerUseAutoPolicy.DecideCommandAuto(snap("ls /etc"), workspace).Outcome, "outside workspace refused");
            AssertEqual("refuse", ComputerUseAutoPolicy.DecideCommandAuto(snap("sudo ls"), workspace).Outcome, "privilege refused");
            AssertEqual("refuse", ComputerUseAutoPolicy.DecideCommandAuto(snap("rm -r ."), workspace).Outcome, "broad delete refused");
            AssertEqual("refuse", ComputerUseAutoPolicy.DecideCommandAuto(snap("node script.js"), workspace).Outcome, "refused interpreter");
            AssertEqual("refuse", ComputerUseAutoPolicy.DecideCommandAuto(snap("echo a; rm -rf /"), workspace).Outcome, "uncharted shell refused");
            var write = ComputerUseAutoPolicy.DecideCommandAuto(snap("mkdir newdir"), workspace);
            AssertEqual("review", write.Outcome, "workspace write needs review");
            AssertEqual("write", ((ComputerUseTerminalAutoCard)write.Card!).ReviewClass, "write class");
            AssertEqual(".", ((ComputerUseTerminalAutoCard)write.Card!).Cwd, "workspace-relative cwd");
            AssertEqual(true, ComputerUseAutoPolicy.IsAskReadOnlyCommand(snap("pwd")), "ask pwd");
            AssertEqual(false, ComputerUseAutoPolicy.IsAskReadOnlyCommand(snap("ls /tmp")), "ask still waits on paths");
            AssertEqual(false, ComputerUseAutoPolicy.IsAskReadOnlyCommand(snap("rm x")), "ask never mutates");
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }

        AssertEqual(true, ComputerUseAutoPolicy.CardBytes(new ComputerUseTerminalAutoCard(".", "pwd", "write")) > 0, "card has bytes");
    }

    // -- Auto review ----------------------------------------------------------

    private static ComputerUseAutoReviewConsultation ReviewConsultation(
        ComputerUseAutoDecision decision,
        Func<ComputerUseAutoReviewRequest, CancellationToken, Task<ComputerUseAutoReviewOutcome>>? review,
        Dictionary<string, string>? cache = null,
        int? timeoutMs = null)
    {
        cache ??= new Dictionary<string, string>(StringComparer.Ordinal);
        return new ComputerUseAutoReviewConsultation
        {
            Decision = decision,
            SessionId = "session-a",
            CacheScope = "turn-a",
            TimeoutMs = timeoutMs,
            CacheGet = key => cache.TryGetValue(key, out var verdict) ? verdict : null,
            CacheSet = (key, verdict) => cache[key] = verdict,
            Review = review,
        };
    }

    private static ComputerUseAutoCard ReviewCard()
    {
        return new ComputerUseComputerAutoCard("press_keys", "Notes", "t", "Control+c", string.Empty, string.Empty, string.Empty);
    }

    private static void TestsAutoReview()
    {
        var allow = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Allow("read-only"), null)).GetAwaiter().GetResult();
        AssertEqual(true, allow.Proceed, "cage allow proceeds");
        var refuse = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Refuse("no"), null)).GetAwaiter().GetResult();
        AssertEqual(false, refuse.Proceed, "cage refuse stops");

        // Cache short-circuits the reviewer.
        var cache = new Dictionary<string, string>(StringComparer.Ordinal);
        var first = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()),
            (_, _) => Task.FromResult(new ComputerUseAutoReviewOutcome("allow", "model_allow", true, null)),
            cache)).GetAwaiter().GetResult();
        AssertEqual(true, first.Proceed, "model allow proceeds");
        AssertEqual(1, cache.Count, "verdict cached");
        var calls = 0;
        var second = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()),
            (_, _) => { calls++; return Task.FromResult(new ComputerUseAutoReviewOutcome("refuse", "model_refuse", true, null)); },
            cache)).GetAwaiter().GetResult();
        AssertEqual(true, second.Proceed, "cached allow wins");
        AssertEqual(0, calls, "cached review skips the model");

        // Missing reviewer fails closed without caching.
        var missingCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()), null, missingCache)).GetAwaiter().GetResult();
        AssertEqual(false, missing.Proceed, "missing reviewer fails closed");
        AssertEqual("Auto review could not complete.", missing.Reason, "missing reviewer reason");
        AssertEqual(0, missingCache.Count, "missing reviewer leaves cache");

        // Model allow without user text fails closed.
        var noTranscript = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()),
            (_, _) => Task.FromResult(new ComputerUseAutoReviewOutcome("allow", "model_allow", false, null)))).GetAwaiter().GetResult();
        AssertEqual(false, noTranscript.Proceed, "allow without user text fails closed");

        // Fast refusal without user text is stored, not escalated.
        var fastCalls = 0;
        var fastRefuse = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()),
            (_, _) =>
            {
                fastCalls++;
                return Task.FromResult(new ComputerUseAutoReviewOutcome("refuse", "model_refuse", false, null));
            })).GetAwaiter().GetResult();
        AssertEqual(false, fastRefuse.Proceed, "fast refuse stops");
        AssertEqual(1, fastCalls, "no thinking after transcript-less refuse");

        // Fast refusal with user text escalates to thinking.
        var stages = new List<ComputerUseAutoReviewStage>();
        var escalated = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()),
            (request, _) =>
            {
                stages.Add(request.Stage);
                return request.Stage == ComputerUseAutoReviewStage.Fast
                    ? Task.FromResult(new ComputerUseAutoReviewOutcome("refuse", "model_refuse", true, null))
                    : Task.FromResult(new ComputerUseAutoReviewOutcome("allow", "model_allow", true, null));
            })).GetAwaiter().GetResult();
        AssertEqual(true, escalated.Proceed, "thinking allow proceeds");
        AssertEqual(ComputerUseAutoReviewStage.Thinking, escalated.Stage, "thinking stage recorded");
        AssertEqual("fast,thinking", string.Join(',', stages.Select(stage => stage == ComputerUseAutoReviewStage.Fast ? "fast" : "thinking")), "both stages ran");

        // Timeout fails closed.
        var timedOut = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()),
            async (_, token) =>
            {
                await Task.Delay(5000, token).ConfigureAwait(false);
                return new ComputerUseAutoReviewOutcome("allow", "model_allow", true, null);
            },
            timeoutMs: 50)).GetAwaiter().GetResult();
        AssertEqual(false, timedOut.Proceed, "timeout fails closed");
        AssertEqual(ComputerUseAutoReviewStage.Fast, timedOut.Stage, "timeout stage recorded");

        // Cancelled consultation ends before review.
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var ended = ComputerUseAutoReview.ConsultAsync(ReviewConsultation(
            ComputerUseAutoDecision.Review("needs review", ReviewCard()),
            (_, _) => Task.FromResult(new ComputerUseAutoReviewOutcome("allow", "model_allow", true, null))), cancelled.Token).GetAwaiter().GetResult();
        AssertEqual(false, ended.Proceed, "cancelled review stops");
        AssertEqual("Auto approval ended before review.", ended.Reason, "cancelled reason");
    }

    // -- Runtime ---------------------------------------------------------------

    private sealed class FakeDaemon : IComputerUseDaemonConnector
    {
        public int ConnectCalls;
        public Task<ComputerUseDaemonEndpoint> ConnectAsync(string binaryPath, string storeRoot, CancellationToken cancellationToken)
        {
            ConnectCalls++;
            return Task.FromResult(new ComputerUseDaemonEndpoint("fixture-credential", "ipc://fixture-auv"));
        }

        public Task StopAsync() => Task.CompletedTask;
    }

    private sealed class FakeExecutor : IComputerUseExecutor
    {
        public List<List<string>> SeenArgv = new();
        public string? SeenCredential;
        public Func<IReadOnlyList<string>, Task<ComputerUseExecResult>>? Behavior;

        public Task<ComputerUseExecResult> ExecuteAsync(string binaryPath, IReadOnlyList<string> argv, IReadOnlyDictionary<string, string?> environment, string credential, CancellationToken cancellationToken)
        {
            SeenArgv.Add(new List<string>(argv));
            SeenCredential = credential;
            return Behavior!(argv);
        }
    }

    private sealed record RuntimeHarness(
        ComputerUseRuntime Runtime,
        ComputerUsePendingActionManager Actions,
        FakeDaemon Daemon,
        FakeExecutor Executor,
        string StoreRoot,
        string Home)
    {
        public void Dispose()
        {
            Runtime.DisposeAsync().GetAwaiter().GetResult();
            Directory.Delete(Home, recursive: true);
        }
    }

    private static RuntimeHarness StartRuntime(bool requireAttribution = false)
    {
        var home = Path.Combine(Path.GetTempPath(), "w05-cu-" + Guid.NewGuid().ToString("N"));
        var store = Path.Combine(home, "store");
        Directory.CreateDirectory(store);
        var actions = new ComputerUsePendingActionManager();
        var daemon = new FakeDaemon();
        var executor = new FakeExecutor
        {
            Behavior = _ => Task.FromResult(new ComputerUseExecResult(0, "{\"ok\":true}", string.Empty)),
        };
        var runtime = new ComputerUseRuntime(new ComputerUseRuntimeOptions
        {
            BinaryPathProvider = () => "/fake/auv",
            StoreRoot = store,
            ActionManager = actions,
            RequireAttribution = requireAttribution,
            Daemon = daemon,
            Executor = executor,
        });
        return new RuntimeHarness(runtime, actions, daemon, executor, store, home);
    }

    private static void TestsRuntimeGating()
    {
        var harness = StartRuntime();
        try
        {
            var runtime = harness.Runtime;
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(["serve", "--help"], null, null)).GetAwaiter().GetResult(),
                "Use invoke", "shell commands rejected before the daemon");
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(["invoke", "window.list", "--store-root", "elsewhere"], null, null)).GetAwaiter().GetResult(),
                "managed by Dahlia", "route overrides rejected");
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(["invoke", "window.list", "--credential-stdin"], null, null)).GetAwaiter().GetResult(),
                "managed by Dahlia", "credential flag rejected");
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(["invoke", "scan.frame"], null, null)).GetAwaiter().GetResult(),
                "Use invoke", "unadmitted commands rejected");
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(["invoke", "app.activate", "x"], "act_missing", Attribution7())).GetAwaiter().GetResult(),
                "not found", "unknown approval rejected before the daemon");
            AssertEqual(0, harness.Daemon.ConnectCalls, "gating never starts the daemon");

            var strict = StartRuntime(requireAttribution: true);
            try
            {
                AssertThrows<ComputerUseExecutionError>(
                    () => strict.Runtime.RunAsync(new ComputerUseRunInput(["invoke", "window.list"], null, null)).GetAwaiter().GetResult(),
                    "attribution is required", "attribution required by default");
                AssertThrows<ComputerUseExecutionError>(
                    () => strict.Runtime.RunAsync(new ComputerUseRunInput(["invoke", "window.list"], null, new ComputerUseAttribution("s", null, null, 7)), 7).GetAwaiter().GetResult(),
                    "turn ID", "turn and call required");
            }
            finally
            {
                strict.Dispose();
            }

            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(["invoke", "app.activate", "x"], null, Attribution7())).GetAwaiter().GetResult(),
                "actionId missing", "mutations need an approval");
        }
        finally
        {
            harness.Dispose();
        }
    }

    private static void TestsRuntimeExecution()
    {
        var harness = StartRuntime();
        try
        {
            var runtime = harness.Runtime;

            // Help runs without attribution and without --json.
            var help = runtime.RunAsync(new ComputerUseRunInput(["invoke", "--help"], null, null)).GetAwaiter().GetResult();
            AssertEqual(0, help.ExitCode, "help exit");
            AssertEqual(ComputerUseExecutionState.Executed, help.ExecutionState, "help executed");
            AssertEqual(false, harness.Executor.SeenArgv[0].Contains("--json"), "help keeps text output");

            // Read-only observation runs through the daemon.
            var observed = runtime.RunAsync(
                new ComputerUseRunInput(["invoke", "window.list"], null, Attribution7()),
                7).GetAwaiter().GetResult();
            AssertEqual("{\"ok\":true}", observed.Output, "observation output");
            var sent = harness.Executor.SeenArgv[1];
            AssertEqual(true, sent.Contains("--json"), "json appended");
            AssertEqual(harness.StoreRoot, sent[sent.IndexOf("--store-root") + 1], "store root appended");
            AssertEqual("--credential-stdin", sent[0], "credential flag first");
            AssertEqual("fixture-credential", harness.Executor.SeenCredential, "launcher credential used");

            // Approved mutation consumes the approval and settles it.
            var argv = new List<string> { "invoke", "app.activate", "fixture-app" }.AsReadOnly();
            var action = harness.Actions.CreatePendingAction(Attribution7(call: "exec-a"), argv);
            harness.Actions.Approve(action.Id);
            var done = runtime.RunAsync(new ComputerUseRunInput(argv, action.Id, Attribution7(call: "exec-a")), 7).GetAwaiter().GetResult();
            AssertEqual(0, done.ExitCode, "mutation exit");
            var settlement = harness.Actions.Get(action.Id)!.Settlement!;
            AssertEqual("success", settlement.Outcome, "mutation settled success");
            AssertEqual(ComputerUseExecutionState.Executed, settlement.ExecutionState, "mutation settlement state");
            AssertThrows<InvalidOperationException>(
                () => harness.Actions.Consume(action.Id, argv, Attribution7(call: "exec-a")),
                "already been consumed", "approval is single-use");

            // Nonzero exits settle as failures but keep the queue alive.
            harness.Executor.Behavior = _ => Task.FromResult(new ComputerUseExecResult(3, "{}", "bad flag"));
            var argv2 = new List<string> { "invoke", "app.activate", "other-app" }.AsReadOnly();
            var action2 = harness.Actions.CreatePendingAction(Attribution7(call: "exec-b"), argv2);
            harness.Actions.Approve(action2.Id);
            var failed = runtime.RunAsync(new ComputerUseRunInput(argv2, action2.Id, Attribution7(call: "exec-b")), 7).GetAwaiter().GetResult();
            AssertEqual(3, failed.ExitCode, "nonzero exit preserved");
            AssertEqual("failed", harness.Actions.Get(action2.Id)!.Settlement!.Outcome, "nonzero settles failed");
            AssertEqual(3, harness.Actions.Get(action2.Id)!.Settlement!.ExitCode, "exit code settled");

            // Spawn failures never execute and release the approval as cancelled.
            harness.Executor.Behavior = _ => Task.FromException<ComputerUseExecResult>(new ComputerUseSpawnException("ENOENT"));
            var argv3 = new List<string> { "invoke", "app.activate", "gone-app" }.AsReadOnly();
            var action3 = harness.Actions.CreatePendingAction(Attribution7(call: "exec-c"), argv3);
            harness.Actions.Approve(action3.Id);
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(argv3, action3.Id, Attribution7(call: "exec-c")), 7).GetAwaiter().GetResult(),
                "ENOENT", "spawn failure surfaces");
            AssertEqual(ComputerUseExecutionState.NotExecuted, harness.Actions.Get(action3.Id)!.Settlement!.ExecutionState, "spawn failure never executed");

            // Unknown failures poison mutations but spare observations.
            harness.Executor.Behavior = _ => Task.FromException<ComputerUseExecResult>(new ComputerUseUnknownExecutionException("killed"));
            var argv4 = new List<string> { "invoke", "app.activate", "risk-app" }.AsReadOnly();
            var action4 = harness.Actions.CreatePendingAction(Attribution7(call: "exec-d"), argv4);
            harness.Actions.Approve(action4.Id);
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(argv4, action4.Id, Attribution7(call: "exec-d")), 7).GetAwaiter().GetResult(),
                "killed", "unknown failure surfaces");
            AssertEqual(ComputerUseExecutionState.Unknown, harness.Actions.Get(action4.Id)!.Settlement!.ExecutionState, "unknown state settled");
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.ExecuteInSlotAsync<int>((_, _) => Task.FromResult(0)).GetAwaiter().GetResult(),
                "blocked", "terminal dispatch blocked after risk");
            harness.Executor.Behavior = _ => Task.FromResult(new ComputerUseExecResult(0, "[]", string.Empty));
            var after = runtime.RunAsync(new ComputerUseRunInput(["invoke", "window.list"], null, Attribution7(call: "after-risk")), 7).GetAwaiter().GetResult();
            AssertEqual(ComputerUseExecutionState.Executed, after.ExecutionState, "observations survive risk");

            var argv5 = new List<string> { "invoke", "app.activate", "late-app" }.AsReadOnly();
            var action5 = harness.Actions.CreatePendingAction(Attribution7(call: "exec-e"), argv5);
            harness.Actions.Approve(action5.Id);
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(argv5, action5.Id, Attribution7(call: "exec-e")), 7).GetAwaiter().GetResult(),
                "unconfirmed background", "mutations stay blocked");

            // Disposal rejects queued and future work.
            runtime.DisposeAsync().GetAwaiter().GetResult();
            AssertThrows<ComputerUseExecutionError>(
                () => runtime.RunAsync(new ComputerUseRunInput(["invoke", "--help"], null, null)).GetAwaiter().GetResult(),
                "stopped", "run after dispose rejected");
        }
        finally
        {
            try
            {
                Directory.Delete(harness.Home, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static void TestsReadImage()
    {
        var harness = StartRuntime();
        try
        {
            var runtime = harness.Runtime;
            AssertThrows<InvalidOperationException>(
                () => runtime.ReadImageAsync(Path.Combine(Path.GetTempPath(), "w05-outside.png")).GetAwaiter().GetResult(),
                "this Dahlia computer-use store", "outside store refused");
            AssertThrows<InvalidOperationException>(
                () => runtime.ReadImageAsync(Path.Combine(harness.StoreRoot, "missing.png")).GetAwaiter().GetResult(),
                "smaller than 8 MiB", "missing file refused");

            var png = Path.Combine(harness.StoreRoot, "shot.png");
            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
            File.WriteAllBytes(png, pngBytes);
            var url = runtime.ReadImageAsync(png).GetAwaiter().GetResult();
            AssertEqual(true, url.StartsWith("data:image/png;base64,", StringComparison.Ordinal), "png data url");
            var jpeg = Path.Combine(harness.StoreRoot, "shot.jpg");
            File.WriteAllBytes(jpeg, [0xFF, 0xD8, 0xFF, 0xE0, 9, 9]);
            AssertEqual(true, runtime.ReadImageAsync(jpeg).GetAwaiter().GetResult().StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal), "jpeg data url");

            var webp = Path.Combine(harness.StoreRoot, "shot.webp");
            var webpBytes = new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P', 1 };
            File.WriteAllBytes(webp, webpBytes);
            AssertThrows<InvalidOperationException>(
                () => runtime.ReadImageAsync(webp).GetAwaiter().GetResult(),
                "no WebP-to-PNG codec", "webp fails closed without a codec");

            var text = Path.Combine(harness.StoreRoot, "note.txt");
            File.WriteAllText(text, "not an image");
            AssertThrows<InvalidOperationException>(
                () => runtime.ReadImageAsync(text).GetAwaiter().GetResult(),
                "must be PNG, JPEG, or WebP", "non-image refused");
        }
        finally
        {
            harness.Dispose();
        }
    }

    // -- Service ---------------------------------------------------------------

    private static ComputerUseService StartService(ComputerUsePendingActionManager actions, Func<ComputerUseApprovalPrompt, CancellationToken, Task<bool>>? confirm = null)
    {
        return new ComputerUseService(actions, new ComputerUseServiceOptions
        {
            BinaryPathProvider = () => "/fake/auv",
            StoreRoot = Path.GetTempPath(),
            SenderId = 7,
            Logger = _ => { },
            PresentConfirmation = confirm,
        });
    }

    private static void TestsServiceApprovals()
    {
        var actions = new ComputerUsePendingActionManager();
        using var service = StartService(actions, (_, _) => Task.FromResult(true));

        // Wrong source never presents.
        var denied = service.PresentComputerUseAsync(new ComputerUseApprovalRequest(
            "act_x", "req_x", new ComputerUseAttribution("s", "t", "c", 9), "server", "tool", "summary")).GetAwaiter().GetResult();
        AssertEqual(false, denied, "wrong source refused");

        // Unknown request never presents.
        var unknown = service.PresentComputerUseAsync(new ComputerUseApprovalRequest(
            "act_x", "req_missing", Attribution7(), "server", "tool", "summary")).GetAwaiter().GetResult();
        AssertEqual(false, unknown, "unknown request refused");

        // A real request presents through the confirmation delegate.
        var request = actions.RegisterRequest("session-s", "turn-s", "call-s", 7);
        var seen = new List<string>();
        using var confirming = StartService(actions, (prompt, _) =>
        {
            seen.Add(prompt.Title);
            return Task.FromResult(prompt.SessionId == "session-s");
        });
        var approved = confirming.PresentComputerUseAsync(new ComputerUseApprovalRequest(
            "act_y", request.Id, new ComputerUseAttribution("session-s", "turn-s", "call-s", 7), "server", "computer_use", "do the thing")).GetAwaiter().GetResult();
        AssertEqual(true, approved, "confirmation approves");
        AssertEqual("tamagotchi.stage.chat-window.computer-tools.computer-use-confirm", seen[0], "confirmation title");

        // Host shutdown invalidates waiting approvals.
        var argv = new List<string> { "invoke", "app.activate", "app" }.AsReadOnly();
        var waiting = actions.CreatePendingAction(new ComputerUseAttribution("session-s", "turn-s", "call-z", 7), argv);
        confirming.DisposeAsync().GetAwaiter().GetResult();
        AssertEqual(ComputerUseActionStatus.Cancelled, actions.Get(waiting.Id)!.Status, "shutdown cancels waiting");
    }

    private static void TestsEventIds()
    {
        AssertEqual("eventa:invoke:computer-use:run", ComputerUseEvents.EventIds["computer-use-run"], "run id");
        AssertEqual("eventa:invoke:computer-use:read-image", ComputerUseEvents.EventIds["computer-use-read-image"], "read-image id");
        AssertEqual("eventa:invoke:computer-use:preview-image", ComputerUseEvents.EventIds["computer-use-preview-image"], "preview-image id");
        AssertEqual("eventa:invoke:computer-use:cancel", ComputerUseEvents.EventIds["computer-use-cancel"], "cancel id");
        AssertEqual("eventa:invoke:chat-request:register", ComputerUseEvents.EventIds["chat-request-register"], "register id");
        AssertEqual("eventa:invoke:chat-request:finish", ComputerUseEvents.EventIds["chat-request-finish"], "finish id");
        AssertEqual("eventa:invoke:chat-request:cancel", ComputerUseEvents.EventIds["chat-request-cancel"], "cancel id");
        AssertEqual("eventa:invoke:terminal-approval:session-grant", ComputerUseEvents.EventIds["session-grant"], "grant id");
    }
}
