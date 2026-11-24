/// <summary>
/// Single-instance guard for the Kirie host: only one host process owns the
/// local runtime resources (fixed localhost services such as the server
/// channel must never bind twice).
///
/// Port of Electron's <c>src/main/app/single-instance.ts</c>
/// (<c>installSingleInstanceGuard</c>). Electron asks the OS for one lock and
/// forwards a second launch to the primary process, which shows the main UI
/// window instead of starting another runtime. Here a process-wide named
/// mutex plays the lock: <see cref="TryAcquire"/> returns null for a
/// secondary process (the caller quits without booting services, mirroring
/// the <c>false</c> return), and <see cref="NotifySecondInstance"/> runs the
/// focus callback (mirroring the <c>second-instance</c> handler that shows
/// the main window).
///
/// This is separate from <c>DahliaAppMutex</c>
/// (<c>dahlia-app-mutex.cs</c>): that mutex shakes hands with the installer
/// (the installer waits on the same name), while this one keeps two host
/// processes from running side by side, so the names must differ.
/// </summary>
internal sealed class KirieSingleInstanceGuard : IDisposable
{
    /// <summary>
    /// Mutex name for the host single-instance lock. It must differ from
    /// <c>DahliaAppMutex.MutexName</c>, which belongs to the installer.
    /// </summary>
    public const string DefaultMutexName = "DahliaKirieSingleInstance";

    private readonly Mutex? _mutex;
    private readonly Action _focusMainWindow;
    private bool _disposed;

    private KirieSingleInstanceGuard(Mutex? mutex, Action focusMainWindow)
    {
        _mutex = mutex;
        _focusMainWindow = focusMainWindow;
    }

    /// <summary>
    /// Tries to become the primary host. Returns null for a secondary
    /// process, which must quit without booting services. Never throws:
    /// when no named mutex can be held, the secondary path (null) is taken.
    /// </summary>
    /// <param name="mutexName">Process-wide lock name.</param>
    /// <param name="focusMainWindow">Shows the main UI window when a later launch forwards here.</param>
    public static KirieSingleInstanceGuard? TryAcquire(string mutexName, Action focusMainWindow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);
        ArgumentNullException.ThrowIfNull(focusMainWindow);

        try
        {
            var mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return null;
            }

            return new KirieSingleInstanceGuard(mutex, focusMainWindow);
        }
        catch (AbandonedMutexException abandoned)
        {
            // The previous holder died without releasing: ownership passes to us.
            return new KirieSingleInstanceGuard(abandoned.Mutex, focusMainWindow);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Forwards a second launch to the primary process: shows the already
    /// running main UI instead of starting another runtime.
    /// </summary>
    public void NotifySecondInstance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _focusMainWindow();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Already released or never owned: shutting down matters more.
            }

            _mutex.Dispose();
        }
    }
}
