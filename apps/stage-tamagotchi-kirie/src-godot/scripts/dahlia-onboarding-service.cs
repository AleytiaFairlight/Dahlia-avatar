using Godot;

/// <summary>
/// Where the main window moves while onboarding is open.
/// </summary>
internal sealed record AdjacentBounds(Vector2I Position, Vector2I Size, float Scale);

/// <summary>
/// Computes where the main window moves while the onboarding window is open.
/// Mirrors computeAdjacentPosition in
/// apps/stage-tamagotchi/src/main/windows/shared/display.ts.
/// Engine-free so the shared test harness can cover the layout math.
/// </summary>
internal static class OnboardingPlacement
{
    /// <summary>
    /// Picks the side of <paramref name="anchor"/> with the most room for
    /// <paramref name="targetSize"/> inside <paramref name="workArea"/>.
    /// Tie-breaking preference: right, then left, then bottom. The target is
    /// scaled down (never up) to fit, down to <paramref name="minScale"/>.
    /// </summary>
    public static AdjacentBounds ComputeAdjacentPosition(
        Rect2I anchor,
        Vector2I targetSize,
        Rect2I workArea,
        int margin = 16,
        float minScale = 0.5f)
    {
        var workRight = workArea.Position.X + workArea.Size.X;
        var workBottom = workArea.Position.Y + workArea.Size.Y;

        var rightSpace = new Vector2I(workRight - (anchor.Position.X + anchor.Size.X + margin), workArea.Size.Y);
        var leftSpace = new Vector2I(anchor.Position.X - workArea.Position.X - margin, workArea.Size.Y);
        var bottomSpace = new Vector2I(
            workArea.Size.X,
            workBottom - (anchor.Position.Y + anchor.Size.Y + margin));

        float MaxScale(Vector2I space)
        {
            if (space.X <= 0 || space.Y <= 0)
            {
                return 0;
            }

            return Math.Min(
                Math.Min((float)space.X / targetSize.X, (float)space.Y / targetSize.Y),
                1);
        }

        // OrderByDescending is stable: ties keep the right, left, bottom preference.
        var sides = new[] { ("right", MaxScale(rightSpace)), ("left", MaxScale(leftSpace)), ("bottom", MaxScale(bottomSpace)) }
            .OrderByDescending(candidate => candidate.Item2)
            .ToArray();
        var best = sides[0];
        var scale = Math.Max(best.Item2, minScale);
        var width = (int)Math.Round(targetSize.X * scale);
        var height = (int)Math.Round(targetSize.Y * scale);

        int ClampX(int x) => Math.Min(Math.Max(x, workArea.Position.X), workRight - width);
        int ClampY(int y) => Math.Min(Math.Max(y, workArea.Position.Y), workBottom - height);
        var centerY = anchor.Position.Y + ((anchor.Size.Y - height) / 2);

        return best.Item1 switch
        {
            "right" => new AdjacentBounds(
                new Vector2I(ClampX(anchor.Position.X + anchor.Size.X + margin), ClampY(centerY)),
                new Vector2I(width, height),
                scale),
            "left" => new AdjacentBounds(
                new Vector2I(ClampX(anchor.Position.X - width - margin), ClampY(centerY)),
                new Vector2I(width, height),
                scale),
            _ => new AdjacentBounds(
                new Vector2I(
                    ClampX(anchor.Position.X + ((anchor.Size.X - width) / 2)),
                    ClampY(anchor.Position.Y + anchor.Size.Y + margin)),
                new Vector2I(width, height),
                scale),
        };
    }
}

/// <summary>
/// Moves the main window aside while onboarding is open and restores it on close.
/// Mirrors createOnboardingService in
/// apps/stage-tamagotchi/src/main/services/airi/onboarding/index.ts.
///
/// The Electron host watches move/resize events to detect a manual move during
/// the aside animation. Godot windows raise no such signal, so the restore step
/// compares the current bounds against the animated target instead: a window the
/// user dragged no longer matches and stays where the user left it.
/// </summary>
internal sealed class OnboardingService : IDisposable
{
    private const double AnimationDurationSeconds = 0.35;

    private readonly Node _owner;
    private readonly Window _mainWindow;
    private readonly OnboardingWindowManager _manager;
    private readonly Action _unsubscribeClosed;
    private Tween? _animation;
    private Rect2I? _savedBounds;
    private Rect2I? _asideBounds;
    private bool _disposed;

    public OnboardingService(Node owner, Window mainWindow, OnboardingWindowManager manager)
    {
        _owner = owner;
        _mainWindow = mainWindow;
        _manager = manager;
        _unsubscribeClosed = manager.OnClosed(RestoreMainWindow);
    }

    /// <summary>
    /// Shows onboarding beside the main window, moving the main window aside.
    /// </summary>
    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        StopAnimation();
        _savedBounds = new Rect2I(_mainWindow.Position, _mainWindow.Size);

        _manager.Show();
        if (!_manager.TryGetBounds(out var onboardingBounds))
        {
            GD.Print("[onboarding] The onboarding window has no bounds; leaving the main window in place.");
            return;
        }

        var workArea = DisplayServer.ScreenGetUsableRect(_mainWindow.CurrentScreen);
        var aside = OnboardingPlacement.ComputeAdjacentPosition(
            onboardingBounds, _savedBounds.Value.Size, workArea);
        _asideBounds = new Rect2I(aside.Position, aside.Size);

        _mainWindow.Size = aside.Size;
        _animation = _owner.CreateTween();
        _animation
            .TweenProperty(
                _mainWindow,
                Window.PropertyName.Position.ToString(),
                aside.Position,
                AnimationDurationSeconds)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
        _mainWindow.Show();
        GD.Print("[onboarding] Moving the main window aside for onboarding.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopAnimation();
        _unsubscribeClosed();
    }

    private void RestoreMainWindow()
    {
        StopAnimation();
        if (_savedBounds is not { } saved)
        {
            return;
        }

        _savedBounds = null;
        // A window the user dragged no longer matches the animated target;
        // Electron keeps such a window where the user left it.
        if (_asideBounds is { } aside && !MatchesAside(aside))
        {
            GD.Print("[onboarding] The main window was moved manually; keeping its position.");
            _asideBounds = null;
            return;
        }

        _asideBounds = null;
        if (_mainWindow.Mode == Window.ModeEnum.Minimized)
        {
            _mainWindow.Mode = Window.ModeEnum.Windowed;
        }

        _mainWindow.Size = saved.Size;
        _animation = _owner.CreateTween();
        _animation
            .TweenProperty(
                _mainWindow,
                Window.PropertyName.Position.ToString(),
                saved.Position,
                AnimationDurationSeconds)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
        _mainWindow.Show();
        GD.Print("[onboarding] Restoring the main window after onboarding.");
    }

    private bool MatchesAside(Rect2I aside)
    {
        var current = new Rect2I(_mainWindow.Position, _mainWindow.Size);
        return TrayWindowGeometry.IsSizeMatch(current.Size, aside.Size)
            && TrayWindowGeometry.IsPositionMatch(current.Position, aside.Position);
    }

    private void StopAnimation()
    {
        _animation?.Kill();
        _animation = null;
    }
}
