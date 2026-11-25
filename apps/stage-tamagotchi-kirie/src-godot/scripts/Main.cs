using System.Diagnostics;
using System.IO;

using Eventa;
using GdKirie.EventaAdapter;
using GdKirie.Notifications;
using GdKirie.Platform;
using GdKirie.Tray;
using Godot;

public partial class Main : Node
{
    private const string PageUrl = "res://src-web/dist/index.html";
    private const string DevWebUrlOption = "kirie-web-url";

    private KirieClient? _kirie;
    private KirieEventaContextHandle? _eventa;
    private GdKiriePlatformHost? _platform;
    private GdKirieNotificationsHost? _notifications;
    private OnboardingWindowManager? _onboarding;
    private SettingsWindowManager? _settings;
    private ChatWindowManager? _chat;
    private WidgetWindowManager? _widgets;
    private SpotlightHost? _spotlight;
    private NoticeWindowManager? _notice;
    private TrayHost? _tray;
    private IDisposable? _trayLabelsRegistration;
    private TrayCompanionShellCoordinator? _trayCompanionShell;
    private IDisposable? _trayCompanionShellRegistration;
    private DeveloperToolsService? _developerTools;
    private IDisposable? _developerToolsRegistration;
    private IDisposable? _displaySnapshotRegistration;
    private DahliaWindowService? _dahliaWindows;
    private DahliaScreenCaptureService? _dahliaScreen;
    private DahliaSceneModelService? _dahliaScene;
    private DahliaGameLauncherService? _dahliaLauncher;
    private WebViewPermissionHandler? _permissions;
    private MicrophonePermissionService? _microphonePermissions;
    private IDisposable? _microphonePermissionRegistration;
    private DahliaErrorReports? _errorReports;
    private IDisposable? _errorReportsRegistration;
    private IDisposable? _dahliaPowerShellRegistration;
    private IDisposable? _dahliaDeviceRegistration;
    private IDisposable? _dahliaPcStateRegistration;
    private DahliaGhostCursorService? _dahliaGhostCursor;
    private IDisposable? _dahliaNetworkScanRegistration;
    private IDisposable? _dahliaSshRegistration;
    private IDisposable? _dahliaMcpCompatRegistration;
    private IDisposable? _dahliaServerChannelCompatRegistration;
    private DahliaAppMutex? _appMutex;
    private DahliaWorkflowBrowserService? _dahliaWorkflow;
    private DahliaWindowRecoveryTracker? _windowRecovery;
    private IDisposable? _quitRegistration;
    private NativeWindowResizeController? _nativeResize;
    private DahliaAutoUpdate? _autoUpdate;
    private ulong _lastInputTicksMsec;

    public override void _Ready()
    {
        DahliaLog.Init();
        if (TryApplyPendingInstallAndQuit())
        {
            return;
        }

        // The installer waits on this mutex (installer.iss AppMutex) so a silent update
        // install never races the running host for its own files.
        _appMutex = DahliaAppMutex.Acquire();
        var window = GetWindow();
        DesktopWindowSizing.ApplyInitialDisplayScale(window);
        _nativeResize = new NativeWindowResizeController(window);
        _kirie = KirieClient.FromNode(GetNode("KirieNode"));
        if (!_kirie.IsAvailable)
        {
            DahliaLog.Write("startup: Kirie is unavailable on this platform; showing nothing.");
            GD.PushError("Kirie is unavailable on this platform.");
            return;
        }
        DahliaLog.Write("startup: Kirie client available.");

        var registry = TrayCompanionShellEvents.Register(
            ChatWindowContracts.Register(
            WidgetContracts.Register(
                AiriDesktopContracts.Register(
                    DahliaContracts.Register(
                    GdKirieNotifications.Register(
                        GdKiriePlatform.Register(new KirieEventaJsonRegistry())))))));
        _eventa = _kirie.CreateEventaContext(registry);
        _platform = GdKiriePlatform.Attach(_eventa.Context, window);
        _notifications = GdKirieNotifications.Attach(_eventa.Context, window);
        _displaySnapshotRegistration = CurrentDisplaySnapshotService.Attach(
            _eventa.Context,
            window);
        // Dahlia's vision and game parity: the window helper (find/capture/tap/peek/
        // watch-events), whole-screen screenshots, the scene model files and the game
        // launcher. Each service answers its channel on non-Windows with an explanation.
        _dahliaWindows = DahliaWindowService.Attach(_eventa.Context, () => new[] { window });
        _dahliaScreen = DahliaScreenCaptureService.Attach(_eventa.Context, () => _dahliaWindows.Helper);
        _dahliaScene = DahliaSceneModelService.Attach(_eventa.Context);
        _dahliaLauncher = DahliaGameLauncherService.Attach(_eventa.Context);
        _microphonePermissions = new MicrophonePermissionService();
        _microphonePermissionRegistration = _microphonePermissions.Attach(
            _eventa.Context,
            ownsPrompt: true);
        // Dahlia: host errors wait in user://dahlia-error-reports.jsonl until
        // a window takes them (dahlia-error-reports.cs), like Electron's
        // dahlia-error-reports.ts. Nothing goes to Sentry.
        _errorReports = new DahliaErrorReports(
            OS.GetUserDataDir(),
            OS.GetName(),
            DahliaErrorReports.ReadAppVersion());
        _errorReportsRegistration = _errorReports.Attach(_eventa.Context);
        // Dahlia: the storage guard runs before any window opens
        // (dahlia-storage-guard-service.cs), and the file server entry is
        // refreshed before the MCP servers start (dahlia-files-service.cs).
        DahliaStorageGuard.Guard(OS.GetUserDataDir());
        DahliaFilesService.Ensure(
            OS.GetUserDataDir(),
            OS.GetExecutablePath(),
            Path.Combine(
                Path.GetDirectoryName(OS.GetExecutablePath()) ?? string.Empty,
                "dahlia-files-mcp.mjs"));
        // Dahlia: her system tools for her other devices (PowerShell, the host
        // name, and the PC state). The window recovery tracker stands ready for
        // a webview crash signal, which the host exposes none of yet.
        _dahliaPowerShellRegistration = DahliaPowerShellService.Attach(_eventa.Context);
        _dahliaDeviceRegistration = DahliaDeviceService.Attach(_eventa.Context);
        _dahliaPcStateRegistration = DahliaPcStateService.Attach(
            _eventa.Context,
            new DahliaPcStateDeps { OwnFocused = window.HasFocus });
        // Dahlia: her ghost cursor (backseat pointing), the local network
        // scanner, SSH from this PC, and her ticket-workflow browser
        // (dahlia-ghost-cursor.cs, dahlia-network-scan.cs, dahlia-ssh.cs,
        // dahlia-workflow-browser.cs). The cursor needs a window of this
        // host; the browser steps answer that Chrome needs its own host.
        _dahliaGhostCursor = DahliaGhostCursorService.Attach(_eventa.Context, this);
        _dahliaNetworkScanRegistration = DahliaNetworkScanService.Attach(_eventa.Context);
        _dahliaSshRegistration = DahliaSshService.Attach(_eventa.Context);
        _dahliaWorkflow = DahliaWorkflowBrowserService.Attach(_eventa.Context);
        // Dahlia: empty answers for the renderer's electron:mcp:* channels (the
        // MCP manager is deferred): list-tools reports no tools, call-tool
        // fails closed, instead of dropping the invokes as unregistered.
        _dahliaMcpCompatRegistration = DahliaElectronMcpCompat.Attach(_eventa.Context);
        // Dahlia: answers for the renderer's electron:server-channel:* channels
        // (the channel server is deferred): get/apply-config use an in-memory
        // stub, get-qr-payload fails closed, instead of dropping the invokes
        // as unregistered.
        _dahliaServerChannelCompatRegistration = DahliaElectronServerChannelCompat.Attach(_eventa.Context);
        _windowRecovery = new DahliaWindowRecoveryTracker();
        _quitRegistration = _eventa.Context.RegisterInvokeHandler(
            AiriDesktopEvents.QuitApp,
            (EmptyPayload _, CancellationToken _) =>
            {
                QuitApplication();
                return Task.FromResult(new EmptyPayload());
            });

        _kirie.WebViewReady += OnWebViewReady;
        _kirie.IpcError += OnIpcError;
        _eventa.Adapter.Error += OnEventaError;

        string initialUrl;
        AboutWindowManager about;
        try
        {
            var rendererUrl = ResolveInitialUrl();
            // Dahlia: the app loads only Dahlia's server, its own updates,
            // and itself (dahlia-network-service.cs), like Electron's
            // restrictNetworkToDahlia().
            if (!DahliaNetworkService.IsAllowedNavigation(rendererUrl))
            {
                DahliaNetworkService.LogBlocked(rendererUrl);
                GD.PushError($"Dahlia blocked the startup URL: {rendererUrl}.");
                return;
            }

            initialUrl = RendererUrl.ForMain(rendererUrl);
            _permissions = new WebViewPermissionHandler(
                _kirie,
                rendererUrl,
                _microphonePermissions);
            _widgets = new WidgetWindowManager(_eventa.Context, this, window,
                registry, rendererUrl, _microphonePermissions);
            _developerTools = new DeveloperToolsService(
                this,
                GetWindow(),
                registry,
                rendererUrl,
                _microphonePermissions,
                _widgets);
            _developerToolsRegistration = _developerTools.Attach(_eventa.Context);
            _onboarding = new OnboardingWindowManager(
                _eventa.Context,
                this,
                GetWindow(),
                registry,
                rendererUrl,
                _microphonePermissions);
            _chat = new ChatWindowManager(
                _eventa.Context,
                this,
                GetWindow(),
                registry,
                rendererUrl,
                _microphonePermissions,
                // A chat window opens only after this method returns, so the settings manager
                // below exists by then.
                chatContext => _settings?.Attach(chatContext)
                    ?? throw new InvalidOperationException(
                        "The settings window manager is unavailable."));
            _spotlight = new SpotlightHost(
                _eventa.Context,
                this,
                GetWindow(),
                registry,
                rendererUrl,
                _microphonePermissions,
                _chat);
            _settings = new SettingsWindowManager(
                _eventa.Context,
                this,
                GetWindow(),
                registry,
                rendererUrl,
                _microphonePermissions,
                _developerTools,
                _spotlight,
                _widgets);
            about = new AboutWindowManager(
                this,
                window,
                registry,
                rendererUrl,
                _microphonePermissions);
            _notice = new NoticeWindowManager(
                _eventa.Context,
                this,
                GetWindow(),
                registry,
                rendererUrl,
                _microphonePermissions);
        }
        catch (InvalidOperationException error)
        {
            DahliaLog.Write($"startup: window setup failed: {error}");
            GD.PushError(error.Message);
            return;
        }

        try
        {
            _tray = new TrayHost(
                this,
                window,
                _settings,
                about,
                QuitApplication);
        }
        catch (Exception error) when (error is TrayException or InvalidOperationException)
        {
            // The application stays usable without a tray, for example on Linux without
            // a StatusNotifierItem host.
            DahliaLog.Write($"startup: tray unavailable, continuing without it: {error.Message}");
            GD.PushError($"The system tray is unavailable: {error.Message}");
        }

        // The main renderer awaits this invoke, and an unanswered invoke never settles.
        // Answer it also when the platform has no tray.
        _trayLabelsRegistration = _eventa.Context.RegisterInvokeHandler(
            AiriDesktopEvents.SetTrayLabels,
            (TrayLabelsPayload labels, CancellationToken _) =>
            {
                _tray?.ApplyLabels(labels);
                return Task.FromResult(new EmptyPayload());
            });

        // Dahlia: the tray companion shell (popover) pin/collapse state. The
        // host owns the state so every renderer shows the same shell, like
        // Electron's tray window manager owns its pin/collapse flags. Close
        // stays a logged no-op until a popover window manager lands: it will
        // hide its window here and call TrayHost.SetCompanionShellOpener for
        // the menu entry (the other Set*Opener hooks wait the same way).
        _trayCompanionShell = new TrayCompanionShellCoordinator();
        _trayCompanionShellRegistration = TrayCompanionShellEvents.Attach(
            _eventa.Context,
            _trayCompanionShell,
            () => GD.Print("[tray] Companion shell close requested; no popover window hosts the shell yet."));

        // Dahlia: the host updates itself (dahlia-auto-update.ts parity). Development and editor
        // runs never check; packaged runs stage releases and install them idle or on quit.
        _lastInputTicksMsec = Time.GetTicksMsec();
        _autoUpdate = CreateDahliaAutoUpdate();

        if (OS.GetCmdlineArgs().Contains("--no-webview"))
        {
            // Diagnostic escape hatch (CI smoke test): boot everything except the
            // native CEF webview, to tell a CEF crash apart from a managed one.
            DahliaLog.Write("startup: --no-webview, skipping webview creation.");
            DahliaLog.Write("startup: main ready (no webview).");
        }
        else
        {
            DahliaLog.Write("startup: services attached; creating the webview.");
            GD.Print($"create_webview initial_url={initialUrl}");
            _kirie.CreateWebView(initialUrl);
            DahliaLog.Write("startup: main ready.");
        }
    }

    public override void _Input(InputEvent inputEvent)
    {
        // Any input resets the update idle timer (the Electron host reads the system idle time;
        // the closest Godot equivalent is the last input the host saw).
        _lastInputTicksMsec = Time.GetTicksMsec();
        _nativeResize?.HandleInput(inputEvent);
    }

    public override void _ExitTree()
    {
        DahliaLog.Write("shutdown: host exiting.");        _autoUpdate?.Dispose();
        _nativeResize?.Dispose();
        _trayLabelsRegistration?.Dispose();
        _trayCompanionShellRegistration?.Dispose();
        _tray?.Dispose();
        _quitRegistration?.Dispose();
        _displaySnapshotRegistration?.Dispose();
        _dahliaLauncher?.Dispose();
        _dahliaScene?.Dispose();
        _dahliaScreen?.Dispose();
        _dahliaWindows?.Dispose();
        _notice?.Dispose();
        _spotlight?.Dispose();
        _widgets?.Dispose();
        _chat?.Dispose();
        _settings?.Dispose();
        _onboarding?.Dispose();
        _developerToolsRegistration?.Dispose();
        _developerTools?.Dispose();
        _microphonePermissions?.Dispose();
        _microphonePermissionRegistration?.Dispose();
        _errorReportsRegistration?.Dispose();
        _errorReports?.Dispose();
        _dahliaPowerShellRegistration?.Dispose();
        _dahliaDeviceRegistration?.Dispose();
        _dahliaPcStateRegistration?.Dispose();
        _dahliaGhostCursor?.Dispose();
        _dahliaNetworkScanRegistration?.Dispose();
        _dahliaSshRegistration?.Dispose();
        _dahliaMcpCompatRegistration?.Dispose();
        _dahliaServerChannelCompatRegistration?.Dispose();
        _dahliaWorkflow?.Dispose();
        _permissions?.Dispose();
        _appMutex?.Dispose();
        _notifications?.Dispose();
        _platform?.Dispose();
        _eventa?.Dispose();
        _kirie?.Dispose();
    }

    public override void _Process(double delta)
    {
        _autoUpdate?.Process(delta);
        _widgets?.Process();
        _chat?.Process();
        _tray?.Process();
        _microphonePermissions?.Process();
    }

    private void QuitApplication()
    {
        // A downloaded update installs when the host quits (dahlia-auto-update.ts parity:
        // autoInstallOnAppQuit). The install stages first; the tree quits either way.
        _autoUpdate?.InstallOnQuitIfReady();
        GetTree().Quit();
    }

    /// <summary>
    /// Applies a staged update left behind by an earlier run (or cleans up what is stale),
    /// then quits before the host boots. The quit-time install covers the normal path; this
    /// covers the rest: a quit that bypassed it, or an installer that never started.
    /// </summary>
    /// <returns>Whether the host is quitting and _Ready must stop.</returns>
    private bool TryApplyPendingInstallAndQuit()
    {
        try
        {
            var staging = Path.Combine(OS.GetUserDataDir(), DahliaPendingInstallIO.StagingDirectoryName);
            var marker = DahliaPendingInstallIO.Read(staging);
            if (marker is null)
            {
                return false;
            }

            var current = DahliaErrorReports.ReadAppVersion() ?? string.Empty;
            var setup = DahliaPendingInstallIO.PickSetupInstaller(marker.Files);
            var setupPresent = setup is not null && File.Exists(Path.Combine(staging, setup));
            var action = DahliaPendingInstallIO.Decide(marker.Version, current, setupPresent);
            if (action == PendingInstallAction.Cleanup)
            {
                DahliaPendingInstallIO.Cleanup(staging, marker);
                return false;
            }

            if (action != PendingInstallAction.InstallAndQuit || setup is null || !OperatingSystem.IsWindows())
            {
                return false;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(staging, setup),
                Arguments = "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES /CLOSEAPPLICATIONS",
                UseShellExecute = true,
                WorkingDirectory = staging,
            });
            DahliaLog.Write($"startup: installing staged {marker.Version}, quitting for the installer");
            GetTree().Quit();
            return true;
        }
        catch (Exception error)
        {
            DahliaLog.Write($"startup: pending install check failed: {error.Message}");
            return false;
        }
    }

    private DahliaAutoUpdate CreateDahliaAutoUpdate()
    {
        if (OS.IsDebugBuild())
        {
            // Development and editor runs never check: updates are off, as in the Electron host.
            return DahliaAutoUpdate.ForDisabled();
        }

        var currentVersion = DahliaErrorReports.ReadAppVersion() ?? "0.0.0";
        var service = new DahliaAutoUpdate(
            new DahliaGodotUpdateSource(
                currentVersion,
                Path.Combine(OS.GetUserDataDir(), "updates"),
                GD.Print),
            () => (Time.GetTicksMsec() - _lastInputTicksMsec) / 1000.0,
            new DahliaAutoUpdateOptions
            {
                Logger = GD.Print,
                CleanOldDownloads = () => DahliaUpdateCleanup.CleanOldKirieDownloadsAsync(
                    OS.GetSystemDir(OS.SystemDir.Downloads),
                    currentVersion),
            });
        service.Start();
        return service;
    }

    private string ResolveInitialUrl()
    {
        var launchUrl = _kirie!.GetLaunchOption(DevWebUrlOption).Trim();
        if (launchUrl.Length > 0)
        {
            return launchUrl;
        }

        var environmentUrl = OS.GetEnvironment("KIRIE_WEB_URL").Trim();
        return environmentUrl.Length > 0 ? environmentUrl : PageUrl;
    }

    private static void OnWebViewReady()
    {
        DahliaLog.Write("signal webview_ready");
        GD.Print("signal webview_ready");
    }

    private void OnIpcError(string error)
    {
        _errorReports?.Queue("ipc-error", $"Kirie IPC error: {error}");
        DahliaLog.Write($"Kirie IPC error: {error}");
        GD.PushError($"Kirie IPC error: {error}");
    }

    private void OnEventaError(KirieEventaError error)
    {
        _errorReports?.Queue("eventa-error", $"Kirie Eventa error: {error.Message}");
        DahliaLog.Write($"Kirie Eventa error: {error.Message}");
        GD.PushError($"Kirie Eventa error: {error.Message}");
    }
}
