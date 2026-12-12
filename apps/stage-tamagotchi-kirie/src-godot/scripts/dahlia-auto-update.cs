using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

/// <summary>Dahlia: the update state, mirroring the desktop host's AutoUpdaterState status.</summary>
internal enum DahliaUpdateStatus
{
    Disabled,
    Idle,
    Checking,
    Available,
    Downloading,
    Downloaded,
    NotAvailable,
    Error,
}

/// <summary>Dahlia: the release an update check found.</summary>
internal sealed record DahliaUpdateInfo(string Version);

/// <summary>
/// Dahlia: one download-progress report, mirroring the desktop host's
/// <c>AutoUpdaterProgress</c>. <see cref="Total"/> stays 0 while the feed
/// names no size (the renderer then shows a bare percentage), and
/// <see cref="Transferred"/> never passes a known total.
/// </summary>
internal sealed record DahliaUpdateProgress(double Percent, long BytesPerSecond, long Transferred, long Total);

/// <summary>
/// Dahlia: the update mechanism behind <see cref="DahliaAutoUpdate"/>. The service owns the
/// schedule; the source owns checking, downloading, and installing, and reports every state
/// change through <see cref="StateChanged"/>.
/// </summary>
internal interface IDahliaUpdateSource
{
    DahliaUpdateStatus Status { get; }

    DahliaUpdateInfo? Info { get; }

    event Action? StateChanged;

    /// <summary>The latest progress of the running download, or null outside one.</summary>
    DahliaUpdateProgress? Progress { get; }

    /// <summary>Raised as a download reports bytes; separate from <see cref="StateChanged"/> so progress never reads as a new release.</summary>
    event Action? ProgressChanged;

    Task CheckForUpdatesAsync();

    Task DownloadUpdateAsync();

    /// <summary>Cancels a running download. The state settles back to Available so it can be retried.</summary>
    Task CancelDownloadAsync();

    Task QuitAndInstallAsync();
}

/// <summary>Dahlia: an update source that never updates (development and editor runs).</summary>
internal sealed class DahliaDisabledUpdateSource : IDahliaUpdateSource
{
    public DahliaUpdateStatus Status => DahliaUpdateStatus.Disabled;

    public DahliaUpdateInfo? Info => null;

    public event Action? StateChanged;

    public DahliaUpdateProgress? Progress => null;

    public event Action? ProgressChanged;

    public Task CheckForUpdatesAsync()
    {
        return Task.CompletedTask;
    }

    public Task DownloadUpdateAsync()
    {
        return Task.CompletedTask;
    }

    public Task CancelDownloadAsync()
    {
        return Task.CompletedTask;
    }

    public Task QuitAndInstallAsync()
    {
        return Task.CompletedTask;
    }
}

internal sealed class DahliaAutoUpdateOptions
{
    /// <summary>Removes old Kirie release files; returns their names. Runs once at start.</summary>
    public Func<Task<IReadOnlyList<string>>>? CleanOldDownloads { get; init; }

    /// <summary>
    /// Whether a downloaded update installs immediately while the startup window is open
    /// (the desktop host installs at start on Windows without waiting for idle). Null
    /// never installs early: the idle and quit paths still apply.
    /// </summary>
    public Func<bool>? ShouldInstallAtStartup { get; init; }

    public Action<string>? Logger { get; init; }
}

/// <summary>
/// Dahlia: updates the host without asking. Mirrors
/// apps/stage-tamagotchi/src/main/dahlia-auto-update.ts: the service downloads a new release as
/// soon as one is found, looks for releases every hour, and installs a downloaded release once
/// the computer has had no input for a while. A downloaded update also installs when the app
/// quits (see <see cref="InstallOnQuitIfReady"/>).
/// Godot owns the lifecycle: Main feeds <see cref="Process"/> every frame, tracks the last input
/// in _Input for the idle check, and calls <see cref="InstallOnQuitIfReady"/> on every quit path.
/// </summary>
internal sealed class DahliaAutoUpdate : IDisposable
{
    /// <summary>How often to look for a new release while the host runs.</summary>
    public const double CheckIntervalSeconds = 60 * 60;

    /// <summary>How long the computer must be unused (no input) before the host installs.</summary>
    public const double IdleSecondsThreshold = 10 * 60;

    /// <summary>How often to look whether the computer is idle once an update is downloaded.</summary>
    public const double InstallPollSeconds = 60;

    private readonly IDahliaUpdateSource _source;
    private readonly Func<double> _idleSeconds;
    private readonly Action<string> _logger;
    private readonly Func<Task<IReadOnlyList<string>>>? _cleanOldDownloads;
    private readonly Func<bool>? _shouldInstallAtStartup;
    private double _checkElapsed;
    private double _installElapsed;
    private bool _installing;
    private bool _startupPending;
    private bool _downloadSuppressed;
    private bool _disposed;

    public DahliaAutoUpdate(
        IDahliaUpdateSource source,
        Func<double> idleSeconds,
        DahliaAutoUpdateOptions? options = null)
    {
        _source = source;
        _idleSeconds = idleSeconds;
        _logger = options?.Logger ?? (_ => { });
        _cleanOldDownloads = options?.CleanOldDownloads;
        _shouldInstallAtStartup = options?.ShouldInstallAtStartup;
    }

    public static DahliaAutoUpdate ForDisabled()
    {
        return new DahliaAutoUpdate(new DahliaDisabledUpdateSource(), () => 0.0);
    }

    /// <summary>
    /// Cleans old downloads once and starts downloading when an update is already available.
    /// Does nothing when updates are off. <see cref="Process"/> drives the schedule after this.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_source.Status == DahliaUpdateStatus.Disabled)
        {
            return;
        }

        if (_cleanOldDownloads is not null)
        {
            Forget(CleanAsync(), "could not clean old Kirie downloads");
        }

        _source.StateChanged += OnSourceStateChanged;
        // The startup window opens here: an update downloaded from the initial check
        // installs without waiting for idle (the desktop host's updating-at-start flow).
        // Start itself never checks — the host kicks one check (PollForCheck) right after —
        // so schedule tests stay deterministic.
        _startupPending = true;
        OnSourceStateChanged();
    }

    /// <summary>
    /// Advances the hourly check timer and the idle-install timer. A downloaded update is
    /// installed by the idle timer; checking again would only find the same release.
    /// </summary>
    public void Process(double delta)
    {
        if (_disposed || _source.Status == DahliaUpdateStatus.Disabled)
        {
            return;
        }

        _checkElapsed += delta;
        if (_checkElapsed >= CheckIntervalSeconds)
        {
            _checkElapsed = 0;
            PollForCheck();
        }

        _installElapsed += delta;
        if (_installElapsed >= InstallPollSeconds)
        {
            _installElapsed = 0;
            PollForInstall();
        }
    }

    /// <summary>The latest progress of the running download, for the update prompt.</summary>
    public DahliaUpdateProgress? DownloadProgress => _source.Progress;

    /// <summary>
    /// One hourly check, unless an update already waits to be installed. A
    /// check is also what lifts a stopped download's suppression: the release
    /// it finds then downloads again, once.
    /// </summary>
    public void PollForCheck()
    {
        if (_source.Status is DahliaUpdateStatus.Downloaded or DahliaUpdateStatus.Downloading)
        {
            return;
        }

        _downloadSuppressed = false;
        Forget(_source.CheckForUpdatesAsync(), "update check failed");
    }

    /// <summary>
    /// Stops a running download and settles back to Available for a retry.
    /// The automatic download the Available state would start stays
    /// suppressed until the next check, so Stop never loops into a fresh
    /// download. Mirrors the desktop host's <c>cancelDownload</c>.
    /// </summary>
    public async Task CancelDownloadAsync()
    {
        if (_disposed || _source.Status == DahliaUpdateStatus.Disabled)
        {
            return;
        }

        _downloadSuppressed = true;
        await _source.CancelDownloadAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Installs a downloaded update once the computer is idle, and only once: the flag stays set
    /// because the host quits after the install starts. The first tick also closes the startup
    /// window: a slower download falls through to this idle path.
    /// </summary>
    public void PollForInstall()
    {
        _startupPending = false;
        if (_installing
            || _source.Status != DahliaUpdateStatus.Downloaded
            || _idleSeconds() < IdleSecondsThreshold)
        {
            return;
        }

        InstallNow($"installing {_source.Info?.Version ?? "the update"} while the computer is idle");
    }

    /// <summary>
    /// The quit-install hook: installs a downloaded update when the host quits, and reports
    /// whether an install started. Every quit path (the QuitApp invoke, the tray Quit item) calls
    /// this before quitting the tree.
    /// </summary>
    public bool InstallOnQuitIfReady()
    {
        if (_disposed
            || _installing
            || _source.Status == DahliaUpdateStatus.Disabled
            || _source.Status != DahliaUpdateStatus.Downloaded)
        {
            return false;
        }

        _installing = true;
        Forget(
            _source.QuitAndInstallAsync(),
            installFailed =>
            {
                _installing = false;
                _logger($"install failed: {installFailed}");
            },
            "install failed");
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _source.StateChanged -= OnSourceStateChanged;
        if (_source is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private void OnSourceStateChanged()
    {
        // The source shares one download between callers, so a repeated 'available' starts nothing new.
        if (_source.Status == DahliaUpdateStatus.Available)
        {
            if (_downloadSuppressed)
            {
                _logger($"download of {_source.Info?.Version ?? "the new release"} stopped; the next check retries it");
                return;
            }

            _logger($"downloading {_source.Info?.Version ?? "the new release"}");
            Forget(_source.DownloadUpdateAsync(), "download failed; trying again at the next check");
            return;
        }

        // The startup window: an update downloaded from the initial check installs at once
        // on platforms the host enables (Windows, like the desktop host), instead of waiting
        // for idle. One shot: afterwards the idle and quit paths own installs.
        if (_source.Status == DahliaUpdateStatus.Downloaded && _startupPending)
        {
            _startupPending = false;
            if (_shouldInstallAtStartup?.Invoke() == true)
            {
                InstallNow($"installing {_source.Info?.Version ?? "the update"} at startup");
            }
        }
    }

    private void InstallNow(string message)
    {
        if (_installing)
        {
            return;
        }

        _installing = true;
        _logger(message);
        Forget(
            _source.QuitAndInstallAsync(),
            installFailed =>
            {
                _installing = false;
                _logger($"install failed; it runs again when the host quits: {installFailed}");
            },
            "install failed");
    }

    private async Task CleanAsync()
    {
        var removed = _cleanOldDownloads is not null ? await _cleanOldDownloads() : [];
        if (removed.Count > 0)
        {
            _logger($"removed old Kirie downloads: {string.Join(", ", removed)}");
        }
    }

    private void Forget(Task task, string warning)
    {
        Forget(task, _ => { }, warning);
    }

    private void Forget(Task task, Action<Exception> onFaulted, string warning)
    {
        _ = task.ContinueWith(
            faulted =>
            {
                if (faulted.IsFaulted && faulted.Exception is not null)
                {
                    var error = faulted.Exception.InnerException ?? faulted.Exception;
                    onFaulted(error);
                    _logger($"{warning}: {error.Message}");
                }
            },
            TaskScheduler.Default);
    }
}

/// <summary>
/// Dahlia: the Kirie update mechanism. Asks Dahlia's server first and GitHub when the server
/// doesn't answer (mirroring the desktop host's auto-updater.ts), downloads the staged release
/// files, and records a pending install that the launcher applies when the host quits (see
/// docs/packaging-updates.md).
/// </summary>
internal sealed class DahliaGodotUpdateSource : IDahliaUpdateSource, IDisposable
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _inflightLock = new();
    private readonly string _currentVersion;
    private readonly string _stagingDirectory;
    private readonly Action<string> _logger;
    private string? _feedBaseUrl;
    private string? _resolvedTag;
    private DahliaUpdateManifest? _pending;
    private Task? _checkInflight;
    private Task? _downloadInflight;
    private CancellationTokenSource? _downloadCancel;
    private bool _installStarted;
    private bool _disposed;

    static DahliaGodotUpdateSource()
    {
        Http.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("Dahlia-Kirie", "1"));
        Http.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public DahliaGodotUpdateSource(string currentVersion, string stagingDirectory, Action<string>? logger = null)
    {
        _currentVersion = currentVersion;
        _stagingDirectory = stagingDirectory;
        _logger = logger ?? (_ => { });
        Status = DahliaUpdateStatus.Idle;
    }

    public DahliaUpdateStatus Status { get; private set; }

    public DahliaUpdateInfo? Info { get; private set; }

    public DahliaUpdateProgress? Progress { get; private set; }

    public event Action? StateChanged;

    public event Action? ProgressChanged;

    /// <summary>
    /// Callers that arrive while a check runs share its task, so the feed resolves once
    /// (the desktop host shares one check promise the same way). Sequential checks still
    /// run: the handoff clears when the run finishes.
    /// </summary>
    public Task CheckForUpdatesAsync()
    {
        lock (_inflightLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _checkInflight ??= RunCheckForUpdatesAsync();
            return _checkInflight;
        }
    }

    private async Task RunCheckForUpdatesAsync()
    {
        try
        {
            await _gate.WaitAsync();
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                SetStatus(DahliaUpdateStatus.Checking, Info);
                var manifest = await ResolveManifestAsync();
                if (DahliaAppVersion.IsUpdateAvailable(manifest.Version, _currentVersion))
                {
                    _pending = manifest;
                    SetStatus(DahliaUpdateStatus.Available, new DahliaUpdateInfo(manifest.Version));
                }
                else
                {
                    _pending = null;
                    SetStatus(
                        DahliaUpdateStatus.NotAvailable,
                        new DahliaUpdateInfo(_currentVersion));
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception error)
        {
            _logger($"update check failed: {error.Message}");
            SetStatus(DahliaUpdateStatus.Error, Info);
        }
        finally
        {
            lock (_inflightLock)
            {
                _checkInflight = null;
            }
        }
    }

    /// <summary>
    /// Callers that arrive while a download runs share its task, so a repeated 'available'
    /// starts nothing new (the desktop host shares one download the same way). A finished
    /// download is not repeated: callers after it return at once.
    /// </summary>
    public Task DownloadUpdateAsync()
    {
        lock (_inflightLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _downloadInflight ??= RunDownloadUpdateAsync();
            return _downloadInflight;
        }
    }

    /// <summary>
    /// Cancels the running download through its token and waits for it to
    /// settle, so the state already reports Available when this returns.
    /// Mirrors the desktop host's <c>cancelDownload</c>.
    /// </summary>
    public async Task CancelDownloadAsync()
    {
        Task? inflight;
        lock (_inflightLock)
        {
            inflight = _downloadInflight;
        }

        _downloadCancel?.Cancel();
        if (inflight is not null)
        {
            try
            {
                await inflight.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A cancelled download settles as Available inside its run; nothing propagates.
            }
        }
    }

    private async Task RunDownloadUpdateAsync()
    {
        using var cancel = new CancellationTokenSource();
        _downloadCancel = cancel;
        var startedAt = DateTimeOffset.UtcNow;
        long transferred = 0;
        var total = _pending?.Files.Sum(file => file.Size) ?? 0;
        try
        {
            await _gate.WaitAsync(cancel.Token);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancel.Token.ThrowIfCancellationRequested();
                if (Status == DahliaUpdateStatus.Downloaded || _pending is null)
                {
                    return;
                }

                SetStatus(DahliaUpdateStatus.Downloading, Info);
                Directory.CreateDirectory(_stagingDirectory);
                // A superseded download's files never linger: sweep everything but the
                // pending-install marker (a dangling marker self-cleans at the next start).
                DahliaPendingInstallIO.SweepUnknownFiles(_stagingDirectory, []);
                foreach (var file in _pending.Files)
                {
                    var path = Path.Combine(_stagingDirectory, file.Name);
                    using var response = await Http.GetAsync(file.Url, cancel.Token);
                    response.EnsureSuccessStatusCode();
                    if (file.Size <= 0 && response.Content.Headers.ContentLength is long length && length > 0)
                    {
                        // The feed named no size: the response length still bounds progress.
                        total = Math.Max(total, transferred + length);
                    }

                    // Land whole: a crash never leaves a partial installer behind under its
                    // real name, so the startup path can never launch half a download.
                    var stagingPath = path + ".part";
                    string digest;
                    using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512))
                    using (var input = await response.Content.ReadAsStreamAsync(cancel.Token))
                    using (var output = new FileStream(stagingPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        var buffer = new byte[81920];
                        int read;
                        while ((read = await input.ReadAsync(buffer.AsMemory(), cancel.Token)) > 0)
                        {
                            hash.AppendData(buffer, 0, read);
                            await output.WriteAsync(buffer.AsMemory(0, read), cancel.Token);
                            transferred += read;
                            ReportProgress(startedAt, transferred, total);
                        }

                        digest = Convert.ToHexString(hash.GetCurrentHash());
                    }

                    if (file.Sha512 is not null
                        && !string.Equals(digest, file.Sha512, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"The staged file failed its checksum: {file.Name}");
                    }

                    File.Move(stagingPath, path, overwrite: true);
                }

                Progress = null;
                SetStatus(DahliaUpdateStatus.Downloaded, Info);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested && !_disposed)
        {
            // Stopped by the user (or a lane switch on the desktop host): back to
            // Available so the download can be retried, never a tight error loop.
            // A partial ".part" never landed; the next download sweeps it.
            _logger($"download of {_pending?.Version ?? "the new release"} stopped");
            Progress = null;
            SetStatus(DahliaUpdateStatus.Available, Info);
        }
        catch (Exception error)
        {
            // Error, not Available: the schedule's 'available' handler downloads at once, so
            // staying Available would retry in a tight loop. The next hourly check finds the
            // same release again and downloads it there, as on the desktop host.
            _logger($"download failed; trying again at the next check: {error.Message}");
            Progress = null;
            SetStatus(DahliaUpdateStatus.Error, Info);
        }
        finally
        {
            if (ReferenceEquals(_downloadCancel, cancel))
            {
                _downloadCancel = null;
            }

            lock (_inflightLock)
            {
                _downloadInflight = null;
            }
        }
    }

    private void ReportProgress(DateTimeOffset startedAt, long transferred, long total)
    {
        var elapsed = Math.Max(0.001, (DateTimeOffset.UtcNow - startedAt).TotalSeconds);
        var bounded = total > 0 ? Math.Min(transferred, total) : transferred;
        var percent = total > 0 ? bounded * 100.0 / total : 0.0;
        Progress = new DahliaUpdateProgress(percent, (long)(transferred / elapsed), bounded, total);
        foreach (var listener in ProgressChanged?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action)listener)();
            }
            catch (Exception error)
            {
                _logger($"Failed to notify download progress listener: {error.Message}");
            }
        }
    }

    public Task QuitAndInstallAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_installStarted || Status != DahliaUpdateStatus.Downloaded || _pending is null)
        {
            return Task.CompletedTask;
        }

        _installStarted = true;
        // The running export cannot replace itself: the staged installer runs detached as the
        // host quits, and the installer (armed by AppMutex, see installer.iss) waits out the
        // exiting host instead of racing it. The marker stays behind so the next start can
        // finish or clean up whatever is left.
        Directory.CreateDirectory(_stagingDirectory);
        var marker = JsonSerializer.Serialize(
            new DahliaPendingInstall(_pending.Version, _pending.Files.Select(file => file.Name).ToList()));
        File.WriteAllText(Path.Combine(_stagingDirectory, DahliaPendingInstallIO.MarkerFileName), marker);
        _logger($"staged {_pending.Version} for install on quit");
        LaunchStagedInstaller();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Starts the staged setup exe detached so it outlives the quitting host. Best effort: when
    /// the installer cannot start, the marker is still there and the next start retries it.
    /// </summary>
    private void LaunchStagedInstaller()
    {
        if (_pending is null || !OperatingSystem.IsWindows())
        {
            return;
        }

        var setup = DahliaPendingInstallIO.PickSetupInstaller(_pending.Files.Select(file => file.Name));
        if (setup is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(_stagingDirectory, setup),
                Arguments = "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES /CLOSEAPPLICATIONS",
                UseShellExecute = true,
                WorkingDirectory = _stagingDirectory,
            });
            _logger($"started {_pending.Version} installer for install on quit");
        }
        catch (Exception error)
        {
            _logger($"staged {_pending.Version} for install on quit, but the installer did not start: {error.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _downloadCancel?.Cancel();
        _gate.Dispose();
    }

    private async Task<DahliaUpdateManifest> ResolveManifestAsync()
    {
        string tag;
        string feedBase;
        try
        {
            var serverReleases = await FetchServerReleasesAsync();
            var serverTag = DahliaUpdateFeed.SelectNewestTagWithAsset(serverReleases, DahliaUpdateFeed.KirieUpdateFile);
            if (serverTag is null)
            {
                throw new InvalidDataException("Dahlia's server listed no finished release");
            }

            tag = serverTag;
            feedBase = DahliaUpdateFeed.FeedUrlForRelease(
                serverReleases,
                tag,
                DahliaUpdateFeed.KirieUpdateFile,
                $"{DahliaUpdateFeed.GitHubReleaseDownloadBaseUrl}/{tag}");
        }
        catch (Exception error)
        {
            // A failed lookup keeps checking the release found before.
            if (_feedBaseUrl is not null && _resolvedTag is not null)
            {
                _logger($"release lookup failed, checking {_resolvedTag} again: {error.Message}");
                return await FetchManifestAsync($"{_feedBaseUrl}/{DahliaUpdateFeed.KirieUpdateFile}");
            }

            // Dahlia's server didn't answer: ask GitHub, like the desktop host: the API
            // first, then the releases.atom fallback when the API fails with it.
            var githubTag = await FetchNewestGitHubTagAsync();
            if (githubTag is null)
            {
                var atom = await FetchNewestAtomManifestAsync();
                if (atom is null)
                {
                    throw new InvalidDataException(
                        $"No release found for the update feed: {error.Message}");
                }

                _resolvedTag = atom.Value.Tag;
                _feedBaseUrl = atom.Value.FeedBase;
                return atom.Value.Manifest;
            }

            tag = githubTag;
            feedBase = $"{DahliaUpdateFeed.GitHubReleaseDownloadBaseUrl}/{tag}";
        }

        var manifest = await FetchManifestAsync($"{feedBase}/{DahliaUpdateFeed.KirieUpdateFile}");
        _resolvedTag = tag;
        _feedBaseUrl = feedBase;
        return manifest;
    }

    private static async Task<IReadOnlyList<DahliaServerRelease>> FetchServerReleasesAsync()
    {
        using var response = await Http.GetAsync(DahliaUpdateFeed.ServerReleasesUrl);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidDataException(
                $"Dahlia's server answered {response.StatusCode}");
        }

        using var payload = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync());
        var releases = DahliaUpdateFeed.ParseReleases(payload.RootElement);
        if (releases.Count == 0)
        {
            throw new InvalidDataException("Dahlia's server listed no releases");
        }

        return releases;
    }

    private static async Task<string?> FetchNewestGitHubTagAsync()
    {
        try
        {
            using var response = await Http.GetAsync(DahliaUpdateFeed.GitHubReleasesApiUrl);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var payload = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync());
            return DahliaUpdateFeed.SelectNewestTagWithAsset(
                DahliaUpdateFeed.ParseReleases(payload.RootElement),
                DahliaUpdateFeed.KirieUpdateFile);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The releases.atom fallback: the newest tag whose manifest actually downloads, newest
    /// first. Atom entries carry no asset list, so a manifest fetch probes each tag (bounded:
    /// at most a few release downloads' worth of 404s). Null when the feed is unreachable or
    /// no recent tag carries the Kirie manifest.
    /// </summary>
    private async Task<(string Tag, string FeedBase, DahliaUpdateManifest Manifest)?> FetchNewestAtomManifestAsync()
    {
        string atom;
        try
        {
            using var response = await Http.GetAsync(DahliaUpdateFeed.GitHubReleasesAtomUrl);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            atom = await response.Content.ReadAsStringAsync();
        }
        catch
        {
            return null;
        }

        var tags = DahliaUpdateFeed.ExtractReleaseTagsFromAtom(atom)
            .Select(tag => new
            {
                Tag = tag,
                Version = tag.StartsWith("v", StringComparison.Ordinal) ? tag[1..] : tag,
            })
            .Where(candidate => DahliaAppVersion.TryParse(candidate.Version, out _, out _, out _, out _))
            .DistinctBy(candidate => candidate.Version)
            .OrderByDescending(candidate => candidate.Version, Comparer<string>.Create(DahliaAppVersion.Compare))
            .Take(5)
            .Select(candidate => candidate.Tag)
            .ToList();
        foreach (var tag in tags)
        {
            var feedBase = $"{DahliaUpdateFeed.GitHubReleaseDownloadBaseUrl}/{tag}";
            try
            {
                var manifest = await FetchManifestAsync($"{feedBase}/{DahliaUpdateFeed.KirieUpdateFile}");
                return (tag, feedBase, manifest);
            }
            catch
            {
                // Not this tag (no Kirie manifest, or a desktop-only release): try older.
            }
        }

        return null;
    }

    private static async Task<DahliaUpdateManifest> FetchManifestAsync(string url)
    {
        using var response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        using var payload = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync());
        return DahliaUpdateManifest.Parse(payload.RootElement, url);
    }

    private void SetStatus(DahliaUpdateStatus status, DahliaUpdateInfo? info)
    {
        Status = status;
        Info = info;
        foreach (var listener in StateChanged?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action)listener)();
            }
            catch (Exception error)
            {
                _logger($"Failed to notify update listener: {error.Message}");
            }
        }
    }
}

/// <summary>Dahlia: one staged file in the Kirie update manifest.</summary>
internal sealed record DahliaUpdateManifestFile(string Name, string Url, string? Sha512, long Size = 0);

/// <summary>
/// Dahlia: the Kirie update manifest (kirie-latest-x64.json) carried by every release.
/// Version 0.12.2-beta.9 files: {"version", "files": [{"name", "url", "sha512"?}], "releaseDate"?}.
/// </summary>
internal sealed record DahliaUpdateManifest(
    string Version,
    IReadOnlyList<DahliaUpdateManifestFile> Files)
{
    public static DahliaUpdateManifest Parse(JsonElement payload, string url)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("version", out var versionElement)
            || versionElement.ValueKind != JsonValueKind.String
            || !payload.TryGetProperty("files", out var filesElement)
            || filesElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"The update manifest has an unexpected shape: {url}");
        }

        var version = versionElement.GetString();
        if (version is null
            || !DahliaAppVersion.TryParse(version, out _, out _, out _, out _))
        {
            throw new InvalidDataException($"The update manifest names no version: {url}");
        }

        var files = new List<DahliaUpdateManifestFile>();
        foreach (var entry in filesElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("name", out var nameElement)
                || nameElement.ValueKind != JsonValueKind.String
                || !entry.TryGetProperty("url", out var urlElement)
                || urlElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var name = nameElement.GetString();
            var fileUrl = urlElement.GetString();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(fileUrl))
            {
                continue;
            }

            // The name becomes a file under the staging folder: it must be a plain file
            // name. Anything with a directory part (or that IS a directory hop) is skipped,
            // so a tampered manifest cannot stage outside the folder or pick the launcher.
            // The colon check also stops drive-relative names ("C:evil") on Windows.
            if (name.IndexOfAny(['/', '\\']) >= 0
                || name.Contains(':')
                || name is "." or ".."
                || Path.IsPathRooted(name)
                || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            {
                continue;
            }

            string? sha = null;
            if (entry.TryGetProperty("sha512", out var shaElement)
                && shaElement.ValueKind == JsonValueKind.String)
            {
                sha = shaElement.GetString();
            }

            var size = entry.TryGetProperty("size", out var sizeElement)
                && sizeElement.ValueKind == JsonValueKind.Number
                && sizeElement.TryGetInt64(out var declaredSize) && declaredSize > 0
                ? declaredSize
                : 0;
            files.Add(new DahliaUpdateManifestFile(name, fileUrl, sha, size));
        }

        if (files.Count == 0)
        {
            throw new InvalidDataException($"The update manifest lists no files: {url}");
        }

        return new DahliaUpdateManifest(version, files);
    }
}

/// <summary>Dahlia: what the launcher applies when the host quits (see docs/packaging-updates.md).</summary>
internal sealed record DahliaPendingInstall(string Version, List<string> Files);
