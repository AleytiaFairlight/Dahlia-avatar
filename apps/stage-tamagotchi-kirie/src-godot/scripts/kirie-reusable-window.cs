/// <summary>
/// One window that is created on demand and created again after it closes.
///
/// Port of Electron's
/// <c>src/main/libs/electron/window-manager/reusable.ts</c>
/// (<c>createReusableWindow</c>). Managers that own one reusable window
/// (About, Settings, developer windows) wrap their setup function in this
/// instead of reimplementing the lifecycle: <see cref="GetWindowAsync"/>
/// creates the window on first use and hands back the live one afterwards,
/// <see cref="GetOpenWindow"/> peeks without creating, and
/// <see cref="Close"/> closes the open window. A creation that a close
/// overtakes discards its window instead of handing it out, and waiters get
/// <c>InvalidOperationException("Window closed during creation")</c>, exactly
/// like Electron's <c>"Window closed during creation"</c> rejection.
///
/// The owner must call <see cref="NotifyClosed"/> when the window closes
/// (Electron learns this from the window's <c>closed</c> event; Godot
/// managers wire it from <c>TreeExiting</c>), or the slot keeps pointing at
/// the dead window.
/// </summary>
internal sealed class KirieReusableWindow<T> where T : class
{
    private readonly Func<Task<T>> _setup;
    private readonly Func<T, bool> _isAvailable;
    private readonly Action<T> _close;
    private readonly object _gate = new();
    private T? _window;
    private Task<T>? _creating;
    private int _generation;

    /// <param name="setup">Creates the window. May be asynchronous.</param>
    /// <param name="isAvailable">Whether a kept window is still usable (Electron's inverted <c>isRendererUnavailable</c>).</param>
    /// <param name="close">Closes a window (used for the live window and for discarding an overtook creation).</param>
    public KirieReusableWindow(Func<Task<T>> setup, Func<T, bool>? isAvailable = null, Action<T>? close = null)
    {
        _setup = setup ?? throw new ArgumentNullException(nameof(setup));
        _isAvailable = isAvailable ?? (_ => true);
        _close = close ?? (_ => { });
    }

    /// <summary>Returns the open window, creating it first when there is none.</summary>
    public Task<T> GetWindowAsync()
    {
        lock (_gate)
        {
            if (_window is not null && _isAvailable(_window))
            {
                return Task.FromResult(_window);
            }

            if (_creating is not null)
            {
                return _creating;
            }

            _creating = CreateAsync(_generation);
            return _creating;
        }
    }

    /// <summary>Returns the open window without creating one.</summary>
    public T? GetOpenWindow()
    {
        lock (_gate)
        {
            return _window is not null && _isAvailable(_window) ? _window : null;
        }
    }

    /// <summary>
    /// Closes the open window. A window that is still being created closes as
    /// soon as its setup finishes, and callers waiting for it get the
    /// <c>"Window closed during creation"</c> error.
    /// </summary>
    public void Close()
    {
        T? window;
        lock (_gate)
        {
            _generation++;
            window = _window;
        }

        if (window is not null && _isAvailable(window))
        {
            _close(window);
        }
    }

    /// <summary>
    /// Reports that a window closed, so the slot stops pointing at it. Call
    /// from the window's <c>TreeExiting</c> (or equivalent) handler.
    /// </summary>
    public void NotifyClosed(T closed)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_window, closed))
            {
                _window = null;
            }
        }
    }

    private async Task<T> CreateAsync(int generation)
    {
        T created;
        try
        {
            created = await _setup().ConfigureAwait(false);
        }
        catch
        {
            lock (_gate)
            {
                _creating = null;
            }

            throw;
        }

        T? discarded = null;
        lock (_gate)
        {
            _creating = null;
            if (generation != _generation)
            {
                discarded = created;
            }
            else
            {
                _window = created;
            }
        }

        if (discarded is not null)
        {
            _close(discarded);
            throw new InvalidOperationException("Window closed during creation");
        }

        return created;
    }
}
