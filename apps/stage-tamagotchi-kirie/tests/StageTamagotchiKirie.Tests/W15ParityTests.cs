using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;

/// <summary>
/// Parity tests for the Electron main-process features backported after the
/// Kirie 0.10.0 release: in-chat host approvals with grant preview/details
/// and consent tokens (#3793), update download cancel/progress (#3696),
/// Wayland capture timeouts (#3629/#3658), the floating-chat magnet
/// placement (#3638/#3639/#3651), and plugin entrypoints free of cache keys
/// (#3548). Pure .NET only, like W05/W09.
/// </summary>
internal static class W15ParityTests
{
    public static void RunAll()
    {
        TestsGrantPreviewAndToken();
        TestsGrantDetailsAndSameScope();
        TestsHostApprovalAsk();
        TestsHostApprovalTerminalPresent();
        TestsHostApprovalNotifyAway();
        TestsUpdaterCancelAndProgress();
        TestsWaylandCaptureTimeout();
        TestsMagnetGeometry();
        TestsFollowingOffset();
        TestsNewEventIds();
        TestsHostI18nMissing();
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"W15 assert failed ({message}): expected <{expected}>, got <{actual}>.");
        }
    }

    private static T Await<T>(Task<T> task, string message)
    {
        var done = Task.WhenAny(task, Task.Delay(5_000)).GetAwaiter().GetResult();
        if (done != task)
        {
            throw new InvalidOperationException($"W15 assert failed ({message}): timed out.");
        }

        return task.GetAwaiter().GetResult();
    }

    private static void Await(Task task, string message)
    {
        Await(task.ContinueWith(_ => 0), message);
    }

    // -- Grants: preview token, stale consent, details ----------------------

    private static void TestsGrantPreviewAndToken()
    {
        var actions = new ComputerUsePendingActionManager();
        var foreground = new ComputerUseForegroundApp("Notes", "Notes");
        var grants = new ComputerUseApprovalGrants(
            actions,
            () => 7,
            readForegroundApp: () => Task.FromResult<ComputerUseForegroundApp?>(foreground));

        var preview = Await(grants.PreviewAsync(7, "session-a", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto), "computer auto preview");
        AssertEqual(true, preview.Ok, "preview ok");
        AssertEqual("Notes", preview.AppName, "preview freezes the foreground app");
        AssertEqual(false, string.IsNullOrEmpty(preview.Token), "preview carries a token");

        // The owner agreed to Notes. Another app in front before the grant does not change that scope.
        foreground = new ComputerUseForegroundApp("Safari", "Safari");
        var granted = Await(grants.GrantAsync(7, "session-a", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto, preview.Token), "grant with token");
        AssertEqual("auto", granted.Mode, "grant applies auto");
        AssertEqual("Notes", actions.GetAutoGrant(ComputerUseLane.ComputerUse, "session-a", 7)?.FrozenAppName, "agreed scope wins over the new foreground");

        // The token gave its scope once, and a stale one grants nothing.
        var stale = Await(grants.GrantAsync(7, "session-a", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto, preview.Token), "grant with spent token");
        AssertEqual(false, stale.Ok, "spent token refused");
        AssertEqual("consent_stale", stale.UnavailableReason, "spent token reads as stale consent");

        // A fresh preview supersedes an older token for the same chat and lane.
        var first = Await(grants.PreviewAsync(7, "session-b", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto), "first preview");
        var second = Await(grants.PreviewAsync(7, "session-b", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto), "second preview");
        var superseded = Await(grants.GrantAsync(7, "session-b", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto, first.Token), "superseded token");
        AssertEqual("consent_stale", superseded.UnavailableReason, "only the latest note grants");
        var latest = Await(grants.GrantAsync(7, "session-b", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto, second.Token), "latest token");
        AssertEqual("auto", latest.Mode, "latest note grants");

        // Unavailable scopes name their reason, and a token for the wrong mode is stale.
        var denied = new ComputerUseApprovalGrants(
            actions,
            () => 7,
            readForegroundApp: () => Task.FromResult<ComputerUseForegroundApp?>(new ComputerUseForegroundApp("Windows Terminal", "PowerShell")));
        var deniedPreview = Await(denied.PreviewAsync(7, "session-c", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Auto), "denied preview");
        AssertEqual("foreground_denied", deniedPreview.UnavailableReason, "terminal foreground cannot start Auto");

        var noWorkspace = new ComputerUseApprovalGrants(actions, () => 7);
        var workspacePreview = Await(noWorkspace.PreviewAsync(7, "session-c", ComputerUseLane.Terminal, ComputerUseApprovalMode.Auto), "workspace preview");
        AssertEqual("workspace_unavailable", workspacePreview.UnavailableReason, "command Auto needs a workspace");

        var wrongMode = Await(grants.GrantAsync(7, "session-b", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Full, second.Token), "token of another mode");
        AssertEqual("consent_stale", wrongMode.UnavailableReason, "a token names its mode");

        // Ask clears the lane, token or not.
        var ask = Await(grants.GrantAsync(7, "session-b", ComputerUseLane.ComputerUse, ComputerUseApprovalMode.Ask, null), "ask grant");
        AssertEqual("ask", ask.Mode, "ask applies");
        AssertEqual(ComputerUseApprovalMode.Ask, actions.GrantMode(ComputerUseLane.ComputerUse, "session-b", 7), "ask clears the grant");
    }

    private static void TestsGrantDetailsAndSameScope()
    {
        long now = 1_700_000_000_000;
        var actions = new ComputerUsePendingActionManager(autoGrantTtlMs: 30_000, nowUnixMs: () => now);
        var grants = new ComputerUseApprovalGrants(
            actions,
            () => 3,
            readCommandWorkspace: () => Task.FromResult<string?>("/workspace/app"));

        var granted = Await(grants.GrantAsync(3, "session-auto", ComputerUseLane.Terminal, ComputerUseApprovalMode.Auto, null), "command auto grant");
        AssertEqual("auto", granted.Mode, "remembered consent grants without a note");

        var details = actions.GrantDetails(ComputerUseLane.Terminal, "session-auto", 3);
        AssertEqual(ComputerUseApprovalMode.Auto, details.Mode, "details read auto");
        AssertEqual<long?>(now + 30_000, details.ExpiresAt, "details carry the expiry");
        AssertEqual("/workspace/app", details.WorkspaceRoot, "details carry the workspace");

        // Re-granting the same mode and scope keeps the review memory and restarts Auto's time.
        actions.RememberReview(ComputerUseLane.Terminal, "session-auto", 3, "card-1", "allow");
        now += 20_000;
        actions.SetGrant(ComputerUseLane.Terminal, "session-auto", 3, ComputerUseApprovalMode.Auto, workspaceRoot: "/workspace/app");
        AssertEqual("allow", actions.CachedReview(ComputerUseLane.Terminal, "session-auto", 3, "card-1"), "same scope keeps reviews");
        AssertEqual<long?>(now + 30_000, actions.GrantDetails(ComputerUseLane.Terminal, "session-auto", 3).ExpiresAt, "same scope restarts the expiry");

        // A different scope replaces the grant and drops its reviews.
        actions.SetGrant(ComputerUseLane.Terminal, "session-auto", 3, ComputerUseApprovalMode.Auto, workspaceRoot: "/workspace/other");
        AssertEqual<string?>(null, actions.CachedReview(ComputerUseLane.Terminal, "session-auto", 3, "card-1"), "new scope drops reviews");
        AssertEqual("/workspace/other", actions.GrantDetails(ComputerUseLane.Terminal, "session-auto", 3).WorkspaceRoot, "new scope stored");

        // Expired Auto reads as Ask, with no scope left to show.
        now += 31_000;
        var expired = actions.GrantDetails(ComputerUseLane.Terminal, "session-auto", 3);
        AssertEqual(ComputerUseApprovalMode.Ask, expired.Mode, "expired auto returns to ask");
        AssertEqual<string?>(null, expired.WorkspaceRoot, "expired auto keeps no scope");
    }

    // -- Host approvals: ask, terminal present, notify away -----------------

    private static ComputerUseHostApprovalViewPayload ConfirmationView(string actionId) => new(
        "confirmation", actionId, null, "airi-terminal", null, null,
        "Click Save in Notes", "session-a", "turn-a", "call-a", "computer_act");

    private static void TestsHostApprovalAsk()
    {
        var actions = new ComputerUsePendingActionManager();
        var host = new ComputerUseHostApprovals(actions);
        var presented = new List<ComputerUseHostApprovalViewPayload>();
        var settled = new List<ComputerUseHostApprovalSettledPayload>();
        host.Presented += view => presented.Add(view);
        host.Settled += payload => settled.Add(payload);

        var waiting = host.AskAsync(ConfirmationView("act-1"));
        AssertEqual(1, host.List().Count, "ask lists the waiting action");
        AssertEqual("act-1", presented.Single().ActionId, "presented fires at ask");
        AssertEqual(false, host.Decide("act-missing", true), "unknown decision ignored");

        AssertEqual(true, host.Decide("act-1", true), "known decision counts");
        AssertEqual(true, Await(waiting, "ask resolves approved"), "approved ask resolves true");
        AssertEqual(0, host.List().Count, "settled action leaves the list");
        AssertEqual("approved", settled.Single().Outcome, "settled reports approved");
        AssertEqual(false, host.Decide("act-1", false), "action decides once");

        // A rejection resolves false as rejected, and an expiry closes as closed.
        var rejected = host.AskAsync(ConfirmationView("act-2"));
        host.Decide("act-2", false);
        AssertEqual(false, Await(rejected, "ask resolves rejected"), "rejected ask resolves false");
        AssertEqual("rejected", settled[^1].Outcome, "settled reports rejected");

        var expired = host.AskAsync(ConfirmationView("act-3"), expiresAt: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1);
        AssertEqual(false, Await(expired, "ask resolves closed on expiry"), "expired ask resolves false");
        AssertEqual("closed", settled[^1].Outcome, "expiry settles closed");

        // A decision after the action stopped pending closes instead of approving.
        var stale = host.AskAsync(ConfirmationView("act-4"), isPending: () => false);
        host.Decide("act-4", true);
        AssertEqual(false, Await(stale, "stale ask resolves closed"), "stale ask resolves false");
        AssertEqual("closed", settled[^1].Outcome, "stale decision settles closed");

        // Cancellation closes the wait.
        using var cancel = new CancellationTokenSource();
        var cancelled = host.AskAsync(ConfirmationView("act-5"), signal: cancel.Token);
        cancel.Cancel();
        AssertEqual(false, Await(cancelled, "ask resolves closed on cancel"), "cancelled ask resolves false");
        AssertEqual("closed", settled[^1].Outcome, "cancel settles closed");
    }

    private static void TestsHostApprovalTerminalPresent()
    {
        var actions = new ComputerUsePendingActionManager();
        var host = new ComputerUseHostApprovals(actions);
        var presented = new List<ComputerUseHostApprovalViewPayload>();
        host.Presented += view => presented.Add(view);

        var request = actions.RegisterRequest("session-a", "turn-a", "call-a", 5, text: "Read the local time.");
        var cwd = Path.GetTempPath();
        var snapshot = new ComputerUseTerminalSnapshot(
            request.Id, "call-a", "pwsh", ["-c", "Get-Date"], "Get-Date", null, cwd, null, "win32",
            PreparedId: "prep-1", CwdSource: "runner-state", ExecutorPid: 42, ExecutorCwd: cwd);
        var action = actions.CreateTerminalAction(
            request.Id,
            new ComputerUseAttribution("session-a", "turn-a", "call-a", 5),
            "local",
            snapshot,
            new Dictionary<string, object?> { ["command"] = "Get-Date" });

        var waiting = host.PresentAsync(action.Id);
        AssertEqual(1, presented.Count, "terminal present shows one card");
        var view = presented[0];
        AssertEqual("terminal", view.Kind, "terminal card kind");
        AssertEqual(action.Id, view.ActionId, "terminal card action");
        AssertEqual(action.ExpiresAt, view.ExpiresAt, "terminal card expiry");
        AssertEqual("local", view.ServerName, "terminal card server");
        AssertEqual("Read the local time.", view.Submission?.Text, "terminal card carries the chat text");
        AssertEqual(5, view.Submission?.SenderWebContentsId ?? -1, "terminal card carries the sender");
        AssertEqual("prep-1", view.Snapshot?.PreparedId, "terminal card carries the snapshot");

        AssertEqual(true, host.Decide(action.Id, true), "terminal card decision counts");
        AssertEqual(true, Await(waiting, "terminal present resolves"), "approved terminal present resolves true");

        AssertEqual(false, Await(host.PresentAsync("act-missing"), "missing terminal present"), "unknown action presents nothing");
    }

    private static void TestsHostApprovalNotifyAway()
    {
        var actions = new ComputerUsePendingActionManager();
        var notified = new List<ComputerUseHostApprovalViewPayload>();
        Action? notifyClick = null;
        var closed = false;
        var opened = false;
        var revealed = new List<string>();
        var host = new ComputerUseHostApprovals(actions, new ComputerUseHostApprovalOptions
        {
            IsChatFocused = () => false,
            NotifyAway = (view, onClick) =>
            {
                notified.Add(view);
                notifyClick = onClick;
                return new DisposableAction(() => closed = true);
            },
            OpenChat = () =>
            {
                opened = true;
                return Task.CompletedTask;
            },
        });
        host.Revealed += payload => revealed.Add(payload.ActionId);

        var waiting = host.AskAsync(ConfirmationView("act-notify"));
        AssertEqual(1, notified.Count, "unfocused chat notifies away");
        AssertEqual("confirmation", notified[0].Kind, "notification names only the kind");

        notifyClick!();
        // The reveal runs after the chat opens; give it a tick, then decide.
        Thread.Sleep(50);
        AssertEqual(true, opened, "notification click opens the chat");
        AssertEqual("act-notify", string.Join(',', revealed), "chat is shown its card");

        host.Decide("act-notify", false);
        AssertEqual(false, Await(waiting, "notified ask settles"), "notified ask resolves on the card decision");
        AssertEqual(true, closed, "settlement closes the notification");

        // A focused chat window never notifies.
        var focused = new ComputerUseHostApprovals(actions, new ComputerUseHostApprovalOptions
        {
            IsChatFocused = () => true,
            NotifyAway = (_, _) => throw new InvalidOperationException("must not notify"),
        });
        var focusedAsk = focused.AskAsync(ConfirmationView("act-focused"));
        focused.Decide("act-focused", true);
        AssertEqual(true, Await(focusedAsk, "focused ask settles"), "focused ask settles without a notification");
    }

    private sealed class DisposableAction(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    // -- Updater: cancel, suppression, progress -----------------------------

    private static void TestsUpdaterCancelAndProgress()
    {
        var source = new FakeDahliaUpdateSource();
        using var updates = new DahliaAutoUpdate(source, () => 0.0);
        updates.Start();

        source.Emit(DahliaUpdateStatus.Available, new DahliaUpdateInfo("0.9.0"));
        AssertEqual(1, source.DownloadCalls, "available release downloads at once");

        source.EmitProgress(new DahliaUpdateProgress(25, 1024, 100, 400));
        AssertEqual(100L, updates.DownloadProgress?.Transferred ?? -1, "progress passes through");
        AssertEqual(400L, updates.DownloadProgress?.Total ?? -1, "progress total passes through");

        source.Emit(DahliaUpdateStatus.Downloading, new DahliaUpdateInfo("0.9.0"));
        Await(updates.CancelDownloadAsync(), "cancel download");
        AssertEqual(1, source.CancelCalls, "cancel reaches the source");
        AssertEqual(DahliaUpdateStatus.Available, source.Status, "cancelled download settles available");
        // The Available the cancel settled on must not restart the download the user just stopped.
        AssertEqual(1, source.DownloadCalls, "stopped download stays stopped");

        // The next check lifts the suppression; a release found there downloads once.
        updates.PollForCheck();
        AssertEqual(1, source.CheckCalls, "check after stop");
        source.Emit(DahliaUpdateStatus.Available, new DahliaUpdateInfo("0.9.0"));
        AssertEqual(2, source.DownloadCalls, "next check retries the download");

        // A source with nothing running cancels quietly, and progress clears with the download.
        var idle = new DahliaGodotUpdateSource("0.0.1", Path.Combine(Path.GetTempPath(), $"dahlia-idle-{Guid.NewGuid():N}"));
        Await(idle.CancelDownloadAsync(), "idle cancel");
        AssertEqual(DahliaUpdateStatus.Idle, idle.Status, "idle cancel changes nothing");
        AssertEqual<DahliaUpdateProgress?>(null, idle.Progress, "no download, no progress");

        // The manifest names a size when the feed carries one.
        using var payload = JsonDocument.Parse("""
            {"version":"0.9.0","files":[{"name":"setup.exe","url":"https://example.test/setup.exe","size":12345}]}
            """);
        var manifest = DahliaUpdateManifest.Parse(payload.RootElement, "https://example.test/manifest");
        AssertEqual(12345L, manifest.Files[0].Size, "manifest size parses");
    }

    // -- MCP Wayland ---------------------------------------------------------

    private static void TestsWaylandCaptureTimeout()
    {
        var waylandEnv = new Dictionary<string, string>(StringComparer.Ordinal) { ["COMPUTER_USE_EXECUTOR"] = "auv-wayland" };
        AssertEqual(true, KirieMcpProtocol.IsWaylandCaptureCall("airi-terminal", "computer_observe", null, waylandEnv), "observe captures on Wayland");
        AssertEqual(true, KirieMcpProtocol.IsWaylandCaptureCall("airi-terminal", "computer_verify", new JsonObject { ["check"] = "screenshot_ready" }, waylandEnv), "screenshot_ready captures");
        AssertEqual(false, KirieMcpProtocol.IsWaylandCaptureCall("airi-terminal", "computer_verify", new JsonObject { ["check"] = "text_present" }, waylandEnv), "other checks keep the ordinary deadline");
        AssertEqual(false, KirieMcpProtocol.IsWaylandCaptureCall("airi-terminal", "terminal_exec", null, waylandEnv), "terminal calls keep the ordinary deadline");
        AssertEqual(false, KirieMcpProtocol.IsWaylandCaptureCall("other-server", "computer_observe", null, waylandEnv), "only the bundled session pays for consent");
        AssertEqual(false, KirieMcpProtocol.IsWaylandCaptureCall("airi-terminal", "computer_observe", null, null), "no Wayland executor, no capture window");

        AssertEqual(130_000, KirieMcpProtocol.CallTimeoutMs("airi-terminal", "computer_observe", null, waylandEnv), "capture timeout is consent plus request");
        AssertEqual(10_000, KirieMcpProtocol.CallTimeoutMs("airi-terminal", "terminal_exec", null, waylandEnv), "ordinary timeout unchanged");

        var waylandDescription = KirieMcpProtocol.AugmentTerminalExecDescription("Run a command.", waylandCaptureOnly: true);
        AssertEqual(true, waylandDescription.Contains("does not send desktop input", StringComparison.Ordinal), "Wayland description drops desktop input");
        AssertEqual(false, waylandDescription.Contains("desktop observation and input", StringComparison.Ordinal), "Wayland description makes no input promise");
        var desktopDescription = KirieMcpProtocol.AugmentTerminalExecDescription("Run a command.");
        AssertEqual(true, desktopDescription.Contains("AUV desktop observation and input", StringComparison.Ordinal), "desktop description unchanged");
    }

    // -- Floating magnet -----------------------------------------------------

    private static void TestsMagnetGeometry()
    {
        // The shared example: a chat left of the main window touches its left edge.
        var contact = FloatingChatMagnet.NearestChatContact(
            new MagnetRect(400, 300, 520, 640),
            new MagnetRect(1000, 300, 450, 600),
            new MagnetRect(0, 0, 1920, 1080));
        AssertEqual(true, contact is not null, "contact exists beside the main window");
        AssertEqual(480.0, contact!.Value.X, "contact x");
        AssertEqual(300.0, contact.Value.Y, "contact y");
        AssertEqual(-1.0, contact.Value.Normal.X, "contact faces left");
        AssertEqual(80.0, contact.Value.Distance, "contact distance");
        AssertEqual(false, contact.Value.Inside, "chat outside the main window");

        // Pull: free within reach, tears past the tear distance, pushes give way.
        ChatContactPoint At(double distance, bool inside = false) => new(0, 0, new MagnetPoint(-1, 0), distance, inside);
        AssertEqual(0.0, FloatingChatMagnet.PullOnChat(At(FloatingChatMagnet.Reach)).Tension, "within reach, no pull");
        AssertEqual(false, FloatingChatMagnet.PullOnChat(At(FloatingChatMagnet.Tear)).Torn, "at the tear distance still attached");
        AssertEqual(true, FloatingChatMagnet.PullOnChat(At(FloatingChatMagnet.Tear + 1)).Torn, "past the tear distance it tears off");
        var pushed = FloatingChatMagnet.PullOnChat(At(62, inside: true));
        AssertEqual(0.0, pushed.Tension, "a push makes no tension");
        AssertEqual(0.5, pushed.Pressure, "a push halfway presses");
        AssertEqual(-6.0, pushed.Shift, "a push gives way eight pixels at full press");

        AssertEqual(1.0, FloatingChatMagnet.Closeness(FloatingChatMagnet.Reach), "at reach the chat attaches");
        AssertEqual(0.0, FloatingChatMagnet.Closeness(FloatingChatMagnet.Sight), "at sight the frame just shows");
        AssertEqual(0.5, FloatingChatMagnet.Closeness(46), "halfway to sight");
        AssertEqual(0.0, FloatingChatMagnet.Closeness(null), "no contact, no closeness");

        // Side, panel, and column follow the chat's side of the main window.
        var main = new MagnetRect(1000, 300, 450, 600);
        AssertEqual("left", FloatingChatMagnet.ChatSideOf(new MagnetRect(480, 300, 520, 640), main, "right"), "left chat keeps the column left");
        AssertEqual("right", FloatingChatMagnet.ChatSideOf(new MagnetRect(1100, 300, 520, 640), main, "right"), "middle chat keeps the current side");
        var relative = new MagnetRect(0, 0, 440, 520);
        AssertEqual(64.0, FloatingChatMagnet.ChatPanelOf(relative, "left").X, "panel clears the column on the left");
        AssertEqual(376.0, FloatingChatMagnet.ChatPanelOf(relative, "left").Width, "panel width drops the column");
        AssertEqual(384.0, FloatingChatMagnet.ChatColumnOf(relative, "right").X, "column sits far right");
        AssertEqual(56.0, FloatingChatMagnet.ChatColumnOf(relative, "right").Width, "column width");

        // An attached chat resizes only from the edges it does not share with the main window.
        AssertEqual(
            "n,s,w,nw,sw",
            string.Join(',', FloatingChatMagnet.AttachedResizeEdges(new MagnetPoint(-1, 0))),
            "left-attached chat drops its east edges");
    }

    private static void TestsFollowingOffset()
    {
        AssertEqual(
            new Vector2I(-520, -40),
            FloatingChatPlacement.DefaultAttachedOffset(new Vector2I(450, 600), new Vector2I(520, 640)),
            "default attach is left with bottoms in line");

        // The shared example: a chat that no longer fits above comes back in line below.
        AssertEqual<Vector2I?>(
            new Vector2I(-100, 292),
            FloatingChatPlacement.FollowingOffset(
                new Rect2I(1200, 200, 242, 292),
                new Vector2I(440, 520),
                new Rect2I(0, 25, 1920, 1100),
                new Vector2I(-100, -520),
                new Vector2I(-100, -520)),
            "following offset example");

        // A place that still fits stays put.
        AssertEqual<Vector2I?>(
            new Vector2I(-360, 80),
            FloatingChatPlacement.FollowingOffset(
                new Rect2I(1000, 300, 450, 600),
                new Vector2I(360, 520),
                new Rect2I(0, 25, 1920, 1055),
                new Vector2I(-360, 80),
                new Vector2I(-360, 80)),
            "a fitting offset does not move");

        // No room anywhere beside the main window: null, so the host clamps inside instead.
        AssertEqual<Vector2I?>(
            null,
            FloatingChatPlacement.FollowingOffset(
                new Rect2I(0, 0, 100, 100),
                new Vector2I(500, 500),
                new Rect2I(0, 0, 200, 200),
                new Vector2I(-500, 0),
                new Vector2I(-500, 0)),
            "no fitting place reads as null");
    }

    // -- Event ids and i18n ---------------------------------------------------

    private static void TestsNewEventIds()
    {
        AssertEqual("eventa:invoke:terminal-approval:session-grant-preview", ComputerUseEvents.EventIds["session-grant-preview"], "preview channel");
        AssertEqual("eventa:invoke:terminal-approval:session-grant-details", ComputerUseEvents.EventIds["session-grant-details"], "details channel");
        AssertEqual("eventa:invoke:host-approval:list", ComputerUseEvents.EventIds["host-approval-list"], "host approval list channel");
        AssertEqual("eventa:invoke:host-approval:decide", ComputerUseEvents.EventIds["host-approval-decide"], "host approval decide channel");
        AssertEqual("eventa:event:host-approval:presented", ComputerUseEvents.EventIds["host-approval-presented"], "host approval presented channel");
        AssertEqual("eventa:event:host-approval:settled", ComputerUseEvents.EventIds["host-approval-settled"], "host approval settled channel");
        AssertEqual("eventa:event:host-approval:reveal", ComputerUseEvents.EventIds["host-approval-reveal"], "host approval reveal channel");

        AssertEqual("eventa:invoke:electron:windows:chat-floating:move-to", ChatWindowContracts.FloatingMoveTo.Tag, "floating move-to channel");
        AssertEqual("eventa:invoke:electron:windows:chat-floating:move-end", ChatWindowContracts.FloatingMoveEnd.Tag, "floating move-end channel");
    }

    private static void TestsHostI18nMissing()
    {
        var missing = new List<string>();
        var messages = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["en"] = new Dictionary<string, string> { ["hello"] = "Hello" },
            ["fr"] = new Dictionary<string, string>(),
        };
        var i18n = new KirieHostI18n(messages, "fr", onMissing: (locale, key) => missing.Add($"{locale}:{key}"));

        AssertEqual("Hello", i18n.T("hello"), "missing in the locale falls back to English");
        AssertEqual(0, missing.Count, "an English fallback is not missing");
        AssertEqual("no.such.key", i18n.T("no.such.key"), "a wholly unknown key reads as itself");
        AssertEqual("en:no.such.key", string.Join(',', missing), "a key English lacks is reported in the fallback locale");
    }
}
