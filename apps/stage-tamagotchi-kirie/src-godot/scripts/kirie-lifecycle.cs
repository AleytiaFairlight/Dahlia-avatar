/// <summary>
/// Host application lifecycle hooks shared by every window, so one window
/// closing never strands the work another window registered.
///
/// Port of Electron's <c>src/main/libs/bootkit/lifecycle.ts</c>
/// (<c>onAppBeforeQuit</c>, <c>emitAppBeforeQuit</c>,
/// <c>onAppWindowAllClosed</c>, <c>emitAppWindowAllClosed</c>). Both hook
/// lists keep their Electron semantics: registering returns the function
/// that removes the hook (a window must remove its hooks when it closes, or
/// the list keeps the hook and everything it holds for the life of the
/// app), and emitting runs a copy of the list, so a hook that closes a
/// window — which removes its own hooks while the list is being run — can
/// neither skip nor strand the hooks around it.
/// </summary>
internal sealed class KirieLifecycleHooks
{
    private readonly List<Func<Task>> _hooks = new();
    private readonly object _gate = new();

    /// <summary>Adds a hook and returns the function that removes it.</summary>
    public Action On(Func<Task> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        lock (_gate)
        {
            _hooks.Add(hook);
        }

        return () =>
        {
            lock (_gate)
            {
                _hooks.Remove(hook);
            }
        };
    }

    /// <summary>Adds a synchronous hook and returns the function that removes it.</summary>
    public Action On(Action hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        return On(() =>
        {
            hook();
            return Task.CompletedTask;
        });
    }

    /// <summary>Runs every registered hook once, in registration order.</summary>
    public async Task EmitAsync()
    {
        List<Func<Task>> snapshot;
        lock (_gate)
        {
            snapshot = new List<Func<Task>>(_hooks);
        }

        foreach (var hook in snapshot)
        {
            await hook().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The two application hook lists from Electron's bootkit lifecycle module:
/// hooks that run before the host quits, and hooks that run when every
/// window has closed. Wire the former into the host shutdown path and the
/// latter into the all-windows-closed path (see
/// <c>kirie-host-bootstrap.cs</c>).
/// </summary>
internal static class KirieLifecycle
{
    public static readonly KirieLifecycleHooks AppBeforeQuit = new();
    public static readonly KirieLifecycleHooks AppWindowAllClosed = new();

    public static Action OnAppBeforeQuit(Func<Task> hook) => AppBeforeQuit.On(hook);

    public static Action OnAppBeforeQuit(Action hook) => AppBeforeQuit.On(hook);

    public static Task EmitAppBeforeQuitAsync() => AppBeforeQuit.EmitAsync();

    public static Action OnAppWindowAllClosed(Func<Task> hook) => AppWindowAllClosed.On(hook);

    public static Action OnAppWindowAllClosed(Action hook) => AppWindowAllClosed.On(hook);

    public static Task EmitAppWindowAllClosedAsync() => AppWindowAllClosed.EmitAsync();
}
