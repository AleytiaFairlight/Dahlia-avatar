using Eventa;

/// <summary>
/// Power monitor parity for the Kirie host: suspend, resume, lock-screen, and
/// unlock-screen broadcasts. A port of Electron's
/// <c>src/main/services/electron/powerMonitor.ts</c>.
///
/// Differences from Electron:
/// - Electron subscribes app-wide on <c>powerMonitor</c> and releases each
///   subscription with its owning window. Kirie keeps the same per-window
///   attach/detach fan-out, but the OS source needs a Windows message pump
///   (for <c>WM_POWERBROADCAST</c>/<c>WM_WTSSESSION_CHANGE</c>) that Godot
///   does not provide, so the source is injected and reported unwired until
///   a pump lands. Nothing is emitted that the OS never reported.
/// - The owner disposes the service on quit; there is no app-quit hook inside
///   the service.
/// </summary>
internal static class KiriePowerMonitorEvents
{
    public static readonly EventDefinition<EmptyPayload> Suspended =
        new("eventa:event:electron:app:suspended");

    public static readonly EventDefinition<EmptyPayload> Resumed =
        new("eventa:event:electron:app:resumed");

    public static readonly EventDefinition<EmptyPayload> LockScreen =
        new("eventa:event:electron:app:lock-screen");

    public static readonly EventDefinition<EmptyPayload> UnlockScreen =
        new("eventa:event:electron:app:unlock-screen");
}

internal enum KiriePowerReason
{
    Suspend,
    Resume,
    SessionLocked,
    SessionUnlocked,
}

/// <summary>
/// Maps an OS power/session reason to its broadcast channel. Stateless so the
/// shared test project can cover it without a runtime.
/// </summary>
internal static class KiriePowerMonitor
{
    public static EventDefinition<EmptyPayload> ChannelOf(KiriePowerReason reason)
    {
        return reason switch
        {
            KiriePowerReason.Suspend => KiriePowerMonitorEvents.Suspended,
            KiriePowerReason.Resume => KiriePowerMonitorEvents.Resumed,
            KiriePowerReason.SessionLocked => KiriePowerMonitorEvents.LockScreen,
            KiriePowerReason.SessionUnlocked => KiriePowerMonitorEvents.UnlockScreen,
            _ => throw new ArgumentOutOfRangeException(nameof(reason)),
        };
    }
}

/// <summary>
/// Forwards OS power and session notifications to every attached context.
/// Attach one context per window, mirroring Electron's per-window emit;
/// detaching a closed window stops its copies, so a chat mode switch that
/// recreates windows never stacks duplicate subscriptions.
///
/// The OS source is injected: the constructor takes no hard dependency on a
/// notification API because the available host APIs need a Windows message
/// pump that Godot does not provide (see the coordinator wiring snippet).
/// Until the pump lands, <see cref="Simulate"/> drives broadcasts from tests
/// or a future source.
/// </summary>
internal sealed class KiriePowerMonitorService : IDisposable
{
    private readonly HashSet<IEventContext> _contexts = [];
    private readonly IDisposable? _source;
    private bool _disposed;

    public KiriePowerMonitorService(IDisposable? source = null)
    {
        _source = source;
    }

    public void Attach(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _contexts.Add(context);
    }

    public void Detach(IEventContext context)
    {
        _contexts.Remove(context);
    }

    /// <summary>Broadcasts a reason from the OS source (or tests).</summary>
    public void Simulate(KiriePowerReason reason)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var channel = KiriePowerMonitor.ChannelOf(reason);
        var payload = new EmptyPayload();
        foreach (var context in _contexts.ToArray())
        {
            context.Emit(channel, payload);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _contexts.Clear();
        _source?.Dispose();
    }
}
