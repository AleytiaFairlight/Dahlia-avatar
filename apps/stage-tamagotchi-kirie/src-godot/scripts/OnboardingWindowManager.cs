using Eventa;
using GdKirie.EventaAdapter;
using Godot;

internal sealed class OnboardingWindowManager : IDisposable
{
    private const string WindowScenePath = "res://src-godot/onboarding-window.tscn";

    private readonly Node _owner;
    private readonly Window _mainWindow;
    private readonly KirieEventaJsonRegistry _registry;
    private readonly string _rendererUrl;
    private readonly MicrophonePermissionService _microphonePermissions;
    private readonly IDisposable _openRegistration;
    private readonly HashSet<Action> _closedCallbacks = [];
    private OnboardingWindow? _window;
    private bool _disposed;

    public OnboardingWindowManager(
        IEventContext context,
        Node owner,
        Window mainWindow,
        KirieEventaJsonRegistry registry,
        string rendererUrl,
        MicrophonePermissionService microphonePermissions)
    {
        _owner = owner;
        _mainWindow = mainWindow;
        _registry = registry;
        _rendererUrl = rendererUrl;
        _microphonePermissions = microphonePermissions;
        _openRegistration = context.RegisterInvokeHandler(
            AiriDesktopEvents.OpenOnboarding,
            (EmptyPayload _, CancellationToken _) =>
            {
                Open();
                return Task.FromResult(new EmptyPayload());
            });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _closedCallbacks.Clear();
        _openRegistration.Dispose();
    }

    /// <summary>
    /// Shows the onboarding window beside the main window.
    /// The onboarding service calls this before moving the main window aside.
    /// </summary>
    public void Show()
    {
        Open();
    }

    /// <summary>
    /// Reads the onboarding window bounds for the aside placement.
    /// Returns false while the window is not open.
    /// </summary>
    public bool TryGetBounds(out Rect2I bounds)
    {
        if (_window is not null
            && GodotObject.IsInstanceValid(_window)
            && !_window.IsQueuedForDeletion())
        {
            bounds = new Rect2I(_window.Position, _window.Size);
            return true;
        }

        bounds = default;
        return false;
    }

    /// <summary>
    /// Registers a callback for the onboarding window close.
    /// Mirrors OnboardingWindowManager.onClosed in the Electron host.
    /// Returns an unsubscribe action.
    /// </summary>
    public Action OnClosed(Action callback)
    {
        _closedCallbacks.Add(callback);
        return () => _closedCallbacks.Remove(callback);
    }

    private void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_window is null
            || !GodotObject.IsInstanceValid(_window)
            || _window.IsQueuedForDeletion())
        {
            var scene = ResourceLoader.Load<PackedScene>(WindowScenePath)
                ?? throw new InvalidOperationException($"The onboarding window scene is missing: {WindowScenePath}");
            var window = scene.Instantiate<OnboardingWindow>();
            _window = window;
            try
            {
                window.TreeExiting += () => OnWindowClosed(window);
                _owner.AddChild(window);
                window.CurrentScreen = _mainWindow.CurrentScreen;
                DesktopWindowSizing.ApplyInitialDisplayScale(window);
                window.Initialize(_registry, _rendererUrl, _microphonePermissions);
            }
            catch
            {
                window.QueueFree();
                _window = null;
                throw;
            }
        }

        _window.Open(_mainWindow.CurrentScreen);
    }

    private void OnWindowClosed(OnboardingWindow window)
    {
        if (_window == window)
        {
            _window = null;
            foreach (var callback in _closedCallbacks.ToArray())
            {
                try
                {
                    callback();
                }
                catch (Exception error)
                {
                    GD.Print($"[onboarding] Close callback failed: {error.Message}.");
                }
            }
        }
    }
}
