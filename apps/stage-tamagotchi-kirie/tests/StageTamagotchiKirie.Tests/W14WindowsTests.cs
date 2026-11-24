/// <summary>
/// Windows + shared-eventa + host-context parity tests (W14): the fullscreen
/// coordinator, the controls-menu coordinator, the terminal-approval window
/// coordinator, and the extra-window host states, against Electron's
/// <c>apps/stage-tamagotchi/src/main/windows/{main,workspace,controls-menu,
/// terminal-approval,caption,desktop-overlay}</c> and
/// <c>src/shared/eventa</c>.
/// The coordinator wires RunAll into the shared harness; asserts stay local here.
/// </summary>
internal static class W14WindowsTests
{
    public static void RunAll()
    {
        TestsFullscreenEnterExit();
        TestsFullscreenSurfaceReports();
        TestsFullscreenModes();
        TestsFullscreenWorkspaceOpenRequest();
        TestsFullscreenEventIds();
        TestsControlsMenuOpenClose();
        TestsControlsMenuEventIds();
        TestsTerminalApprovalWindowLifecycle();
        TestsTerminalApprovalWindowEventIds();
        TestsCaptionFollowStore();
        TestsDesktopOverlayReadiness();
        TestsErrorReportingSwitch();
        TestsExtraWindowEventIds();
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"W14 [{message}]: expected <{expected}>, got <{actual}>.");
        }
    }

    private static KirieFullscreenGeometry TestGeometry()
    {
        return new KirieFullscreenGeometry(new KirieWindowRectangle(0, 0, 1280, 800), new KirieWindowRectangle(0, 25, 1280, 775));
    }

    private static void TestsFullscreenEnterExit()
    {
        var applied = new List<KirieWindowRectangle>();
        var coordinator = new KirieFullscreenCoordinator(TestGeometry, applied.Add);

        AssertEqual(false, coordinator.IsEntered, "fullscreen starts closed");

        var geometry = coordinator.Enter();
        AssertEqual(true, coordinator.IsEntered, "enter starts the mode");
        AssertEqual(0, geometry.Bounds.X, "enter returns the current bounds");

        coordinator.RequestBounds(new KirieWindowRectangle(0, 25, 1280, 775));
        AssertEqual(1, applied.Count, "bounds request reaches the window");

        var state = coordinator.GetState();
        AssertEqual(0, state?.Home.X, "state keeps the pre-fullscreen home");
        AssertEqual(775, state?.WorkArea.Height, "state keeps the work area");

        var home = coordinator.Exit();
        AssertEqual(0, home.X, "exit restores the home bounds");
        AssertEqual(false, coordinator.IsEntered, "exit ends the mode");
        AssertEqual<KirieFullscreenStatePayload?>(null, coordinator.GetState(), "state is empty after exit");

        try
        {
            coordinator.RequestBounds(new KirieWindowRectangle(0, 0, 10, 10));
            throw new InvalidOperationException("Expected RequestBounds to refuse a closed mode.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("not in fullscreen mode", StringComparison.Ordinal))
        {
        }

        try
        {
            coordinator.Exit();
            throw new InvalidOperationException("Expected Exit to refuse a closed mode.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("not in fullscreen mode", StringComparison.Ordinal))
        {
        }
    }

    private static void TestsFullscreenSurfaceReports()
    {
        var coordinator = new KirieFullscreenCoordinator(TestGeometry, _ => { });

        // A report while closed clears, like Electron's surface assignment.
        coordinator.ReportSurface("settings", ["settings"]);
        AssertEqual(null, coordinator.Surface, "closed mode keeps no surface");
        AssertEqual(0, coordinator.Mounted.Count, "closed mode keeps no mounted surfaces");

        coordinator.Enter();
        coordinator.ReportSurface("settings", ["settings"]);
        AssertEqual("settings", coordinator.Surface, "entered mode keeps the surface");
        AssertEqual("settings", string.Join(',', coordinator.Mounted), "entered mode keeps mounted surfaces");
    }

    private static void TestsFullscreenModes()
    {
        var coordinator = new KirieFullscreenCoordinator(TestGeometry, _ => { });

        AssertEqual(KirieFullscreenMode.Off, coordinator.Mode, "fullscreen starts off");
        coordinator.SetMode(KirieFullscreenMode.SingleWindow);
        AssertEqual(KirieFullscreenMode.SingleWindow, coordinator.Mode, "single-window mode");

        AssertEqual(KirieFullscreenMode.SingleWindow, KirieFullscreenEvents.ParseMode("single-window"), "parses single-window");
        AssertEqual(KirieFullscreenMode.MultiWindow, KirieFullscreenEvents.ParseMode("multi-window"), "parses multi-window");
        AssertEqual(KirieFullscreenMode.Off, KirieFullscreenEvents.ParseMode("off"), "parses off");
        AssertEqual(KirieFullscreenMode.Off, KirieFullscreenEvents.ParseMode("sideways"), "unknown mode falls back to off");
    }

    private static void TestsFullscreenWorkspaceOpenRequest()
    {
        var coordinator = new KirieFullscreenCoordinator(TestGeometry, _ => { });

        AssertEqual<KirieFullscreenOpenRequest?>(null, coordinator.TakeOpenRequest(), "no request before the window opens");

        coordinator.SetFirstOpen(new KirieFullscreenOpenRequest("settings", "/settings/general", null));
        var first = coordinator.TakeOpenRequest();
        AssertEqual("settings", first?.Surface, "first take returns the opening request");
        AssertEqual("/settings/general", first?.Route, "first take keeps the route");
        AssertEqual<KirieFullscreenOpenRequest?>(null, coordinator.TakeOpenRequest(), "the opening request counts once");

        // After a reload the page shows the surface it showed before.
        coordinator.ReportShown("chat", ["chat"]);
        var reloaded = coordinator.TakeOpenRequest();
        AssertEqual("chat", reloaded?.Surface, "reload take returns the shown surface");
        AssertEqual(null, reloaded?.Route, "reload take carries no route");

        coordinator.ClearShown();
        AssertEqual<KirieFullscreenOpenRequest?>(null, coordinator.TakeOpenRequest(), "closed workspace window has no request");
    }

    private static void TestsFullscreenEventIds()
    {
        var ids = KirieFullscreenEvents.EventIds;
        AssertEqual("eventa:invoke:electron:windows:main:fullscreen:enter", ids["main-enter"], "enter channel");
        AssertEqual("eventa:invoke:electron:windows:main:fullscreen:bounds", ids["main-bounds"], "bounds channel");
        AssertEqual("eventa:invoke:electron:fullscreen:surface-changed", ids["surface-changed"], "surface changed channel");
        AssertEqual("eventa:invoke:electron:windows:main:fullscreen:state", ids["main-state"], "state channel");
        AssertEqual("eventa:invoke:electron:windows:workspace:open-request", ids["workspace-open-request"], "workspace request channel");
        AssertEqual("eventa:invoke:electron:fullscreen:exit", ids["exit"], "exit channel");
        AssertEqual("eventa:invoke:electron:fullscreen:mode", ids["set-mode"], "mode channel");
        AssertEqual("eventa:event:electron:fullscreen:open", ids["open"], "open event");
        AssertEqual("eventa:event:electron:fullscreen:close", ids["close"], "close event");
        AssertEqual("eventa:invoke:electron:fullscreen:pack", ids["pack"], "pack channel");
        AssertEqual("eventa:invoke:electron:fullscreen:request-close", ids["request-close"], "request-close channel");
    }

    private static void TestsControlsMenuOpenClose()
    {
        var coordinator = new KirieControlsMenuCoordinator();

        try
        {
            _ = coordinator.OpenAsync();
            throw new InvalidOperationException("Expected OpenAsync to refuse an unmounted page.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("before its page mounted", StringComparison.Ordinal))
        {
        }

        coordinator.ReportPageMounted();
        AssertEqual(true, coordinator.IsPageMounted, "page mounts");

        var open = coordinator.OpenAsync();
        AssertEqual(true, coordinator.HasOpenRequest, "open waits for the close");

        // A request while a menu shows replaces it; the earlier one ends empty.
        var replaced = open;
        var next = coordinator.OpenAsync();
        coordinator.ReportClosed("open-hearing");
        AssertEqual(null, replaced.GetAwaiter().GetResult(), "replaced open ends without an action");
        AssertEqual("open-hearing", next.GetAwaiter().GetResult(), "close answers the open request");
        AssertEqual(false, coordinator.HasOpenRequest, "close clears the open request");

        var doomed = coordinator.OpenAsync();
        coordinator.ReportWindowClosed();
        try
        {
            doomed.GetAwaiter().GetResult();
            throw new InvalidOperationException("Expected a closed window to fail the open.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("menu window closed", StringComparison.Ordinal))
        {
        }

        AssertEqual(false, coordinator.IsPageMounted, "closed window drops the page");
    }

    private static void TestsControlsMenuEventIds()
    {
        var ids = KirieControlsMenuEvents.EventIds;
        AssertEqual("eventa:invoke:electron:windows:controls-menu:open", ids["open"], "menu open channel");
        AssertEqual("eventa:invoke:electron:windows:controls-menu:show", ids["show"], "menu show channel");
        AssertEqual("eventa:invoke:electron:windows:controls-menu:page-mounted", ids["page-mounted"], "menu mounted channel");
        AssertEqual("eventa:invoke:electron:windows:controls-menu:closed", ids["closed"], "menu closed channel");
    }

    private static void TestsTerminalApprovalWindowLifecycle()
    {
        var coordinator = new KirieTerminalApprovalWindowCoordinator();

        AssertEqual<KirieTerminalApprovalPending?>(null, coordinator.PageMounted("missing"), "unknown id mounts nothing");

        var pending = coordinator.Open(null, "terminal-approval", null);
        AssertEqual(false, string.IsNullOrEmpty(pending.Id), "empty id gets a fresh one");

        var mounted = coordinator.PageMounted(pending.Id);
        AssertEqual(pending.Id, mounted?.Id, "page mounts its pending approval");
        AssertEqual("terminal-approval", mounted?.Type, "mount keeps the type");

        AssertEqual(true, coordinator.Decide(pending.Id, "confirm"), "decision settles a pending approval");
        AssertEqual("confirm", coordinator.Decisions.Single().Action, "decision records the action");
        AssertEqual(false, coordinator.Decide(pending.Id, "cancel"), "a second decision never settles twice");
        AssertEqual<KirieTerminalApprovalPending?>(null, coordinator.PageMounted(pending.Id), "settled approvals mount nothing");

        var first = coordinator.Open("action-1", "terminal-approval", null);
        coordinator.Open("action-2", "terminal-approval", null);
        AssertEqual<KirieTerminalApprovalPending?>(null, coordinator.PageMounted(null), "unnamed mount with two pendings stays empty");
        AssertEqual(first.Id, coordinator.PageMounted("action-1")?.Id, "named mount finds its approval");

        coordinator.PageUnmounted("action-1");
        coordinator.PageUnmounted("action-2");
        AssertEqual(0, coordinator.PendingCount, "unmounts drop the pendings");
        coordinator.PageUnmounted("missing");
    }

    private static void TestsTerminalApprovalWindowEventIds()
    {
        var ids = KirieTerminalApprovalWindowEvents.EventIds;
        AssertEqual("eventa:invoke:open:electron:windows:terminal-approval", ids["open"], "approval open channel");
        AssertEqual("eventa:invoke:action:electron:windows:terminal-approval", ids["action"], "approval action channel");
        AssertEqual("eventa:invoke:page-mounted:electron:windows:terminal-approval", ids["page-mounted"], "approval mounted channel");
        AssertEqual("eventa:invoke:page-unmounted:electron:windows:terminal-approval", ids["page-unmounted"], "approval unmounted channel");
    }

    private static void TestsCaptionFollowStore()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"kirie-caption-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var follow = new KirieCaptionFollowStore(dir);
            AssertEqual(true, follow.Get(), "caption follows by default");

            follow.Set(false);
            AssertEqual(false, follow.Get(), "caption stores the flip");
            AssertEqual(false, new KirieCaptionFollowStore(dir).Get(), "caption persists the flip");

            File.WriteAllText(Path.Combine(dir, KirieCaptionFollowStore.FileName), "{oops");
            AssertEqual(true, new KirieCaptionFollowStore(dir).Get(), "corrupt follow reads as following");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsDesktopOverlayReadiness()
    {
        var readiness = new KirieDesktopOverlayReadiness();
        AssertEqual("booting", readiness.Snapshot().State, "overlay boots");

        readiness.Set("ready");
        AssertEqual("ready", readiness.Snapshot().State, "overlay readies");
        AssertEqual(null, readiness.Snapshot().Error, "ready overlays carry no error");

        readiness.Set("degraded", "no compositor");
        AssertEqual("degraded", readiness.Snapshot().State, "overlay degrades");
        AssertEqual("no compositor", readiness.Snapshot().Error, "degraded overlays keep the error");

        readiness.Set("sideways", "junk");
        AssertEqual("booting", readiness.Snapshot().State, "unknown readiness falls back to booting");
    }

    private static void TestsErrorReportingSwitch()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"kirie-error-reporting-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var reporting = new KirieErrorReportingSwitch(dir);
            AssertEqual(true, reporting.Get(), "error reporting defaults on");

            reporting.Set(false);
            AssertEqual(false, new KirieErrorReportingSwitch(dir).Get(), "error reporting persists the switch");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestsExtraWindowEventIds()
    {
        var ids = KirieExtraWindowEvents.EventIds;
        AssertEqual("eventa:invoke:electron:windows:caption-overlay:get-is-following-window", ids["caption-get-following"], "caption follow channel");
        AssertEqual("eventa:event:electron:windows:caption-overlay:is-following-window-changed", ids["caption-following-changed"], "caption changed event");
        AssertEqual("eventa:invoke:electron:windows:desktop-overlay:get-readiness", ids["desktop-overlay-readiness"], "overlay readiness channel");
        AssertEqual("eventa:invoke:app-icon:get", ids["app-icon-get"], "app icon get channel");
        AssertEqual("eventa:invoke:app-icon:set", ids["app-icon-set"], "app icon set channel");
        AssertEqual("eventa:invoke:electron:error-reporting:set", ids["error-reporting-set"], "error reporting channel");
    }
}
