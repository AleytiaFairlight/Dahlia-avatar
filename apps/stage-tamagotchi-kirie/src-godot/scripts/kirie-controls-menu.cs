using System.Text.Json.Serialization;
using Eventa;
using GdKirie.EventaAdapter;

/// <summary>
/// Controls-menu (app menu of the controls island) host coordination: the
/// open request the main window sends, and the close the menu page reports.
/// Port of Electron's <c>windows/controls-menu/index.ts</c> manager contract
/// (<c>electronControlsMenuOpen</c>, <c>electronControlsMenuShow</c>,
/// <c>electronControlsMenuPageMounted</c>,
/// <c>electronControlsMenuClosed</c>), without the window: placement and the
/// transparent menu window stay with the future controls-menu manager, this
/// coordinator only pairs opens with closes. No engine calls; safe under the
/// test harness.
/// </summary>
internal sealed record KirieControlsMenuAnchor(int X, int Y, int Width, int Height);

internal sealed record KirieControlsMenuRequest(KirieControlsMenuAnchor Anchor, string Side, string Align);

internal sealed class KirieControlsMenuCoordinator
{
    private bool _pageMounted;
    private TaskCompletionSource<string?>? _answer;

    public bool IsPageMounted => _pageMounted;

    public bool HasOpenRequest => _answer is not null;

    /// <summary>
    /// The menu page reports it can take requests. The first request waits
    /// for it, like Electron's <c>windowPage.mounted</c>.
    /// </summary>
    public void ReportPageMounted()
    {
        _pageMounted = true;
    }

    /// <summary>
    /// The menu page reports it closed with its exit animation, with the
    /// action the user chose. The host hides the window and answers the open
    /// request, like Electron's <c>close</c>.
    /// </summary>
    public void ReportClosed(string? action)
    {
        var answer = _answer;
        _answer = null;
        answer?.TrySetResult(action);
    }

    /// <summary>
    /// Opens the menu: fails when the page never mounted, like Electron's
    /// "The menu window closed before its page mounted". A request while a
    /// menu shows replaces it, and the earlier request ends without an
    /// action.
    /// </summary>
    public Task<string?> OpenAsync()
    {
        if (!_pageMounted)
        {
            throw new InvalidOperationException("The menu window closed before its page mounted.");
        }

        var replaced = _answer;
        _answer = null;
        replaced?.TrySetResult(null);

        var next = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = next;
        return next.Task;
    }

    /// <summary>The window closed before the menu did: pending opens fail, like Electron's close guard.</summary>
    public void ReportWindowClosed()
    {
        _pageMounted = false;
        var answer = _answer;
        _answer = null;
        answer?.TrySetException(new InvalidOperationException("The menu window closed."));
    }
}

internal sealed record KirieControlsMenuClosedPayload(string? Action);

internal static class KirieControlsMenuEvents
{
    public static readonly InvokeEventDefinition<string?, KirieControlsMenuRequest> OpenMenu =
        new("eventa:invoke:electron:windows:controls-menu:open");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieControlsMenuRequest> ShowMenu =
        new("eventa:invoke:electron:windows:controls-menu:show");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> PageMounted =
        new("eventa:invoke:electron:windows:controls-menu:page-mounted");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieControlsMenuClosedPayload> MenuClosed =
        new("eventa:invoke:electron:windows:controls-menu:closed");

    /// <summary>
    /// The Eventa ids, mirroring
    /// <c>src-web/src/shared/eventa/controls-menu.ts</c>. The C# and
    /// TypeScript tests assert these stay in sync.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EventIds = new Dictionary<string, string>
    {
        ["open"] = "eventa:invoke:electron:windows:controls-menu:open",
        ["show"] = "eventa:invoke:electron:windows:controls-menu:show",
        ["page-mounted"] = "eventa:invoke:electron:windows:controls-menu:page-mounted",
        ["closed"] = "eventa:invoke:electron:windows:controls-menu:closed",
    };

    /// <summary>
    /// Registers the controls-menu invoke payloads. The coordinator calls
    /// this inside the <c>KirieEventaJsonRegistry</c> chain in
    /// <c>Main._Ready</c>; it needs no existing contracts file changed.
    /// </summary>
    public static KirieEventaJsonRegistry Register(KirieEventaJsonRegistry registry)
    {
        return registry
            .RegisterInvoke(
                OpenMenu,
                KirieControlsMenuJsonContext.Default.String,
                KirieControlsMenuJsonContext.Default.KirieControlsMenuRequest)
            .RegisterInvoke(
                ShowMenu,
                KirieControlsMenuJsonContext.Default.EmptyPayload,
                KirieControlsMenuJsonContext.Default.KirieControlsMenuRequest)
            .RegisterInvoke(
                PageMounted,
                KirieControlsMenuJsonContext.Default.EmptyPayload,
                KirieControlsMenuJsonContext.Default.EmptyPayload)
            .RegisterInvoke(
                MenuClosed,
                KirieControlsMenuJsonContext.Default.EmptyPayload,
                KirieControlsMenuJsonContext.Default.KirieControlsMenuClosedPayload);
    }

    /// <summary>
    /// Answers the controls-menu channels from a coordinator the menu manager
    /// owns. <paramref name="showOnWindow"/> places the managed window,
    /// invokes <c>show</c> on the menu page, and focuses it, mirroring
    /// Electron's open path; <c>show</c> itself stays manager-to-page (the
    /// page never invokes it), so this attach registers no <c>show</c>
    /// handler. A request while a menu shows replaces it, like Electron.
    /// </summary>
    public static IDisposable Attach(
        IEventContext context,
        KirieControlsMenuCoordinator coordinator,
        Func<KirieControlsMenuRequest, Task> showOnWindow)
    {
        return new DisposableGroup(
            context.RegisterInvokeHandler(
                OpenMenu,
                async (KirieControlsMenuRequest request, CancellationToken _) =>
                {
                    await showOnWindow(request).ConfigureAwait(false);
                    return await coordinator.OpenAsync().ConfigureAwait(false);
                }),
            context.RegisterInvokeHandler(
                PageMounted,
                (EmptyPayload _, CancellationToken _) =>
                {
                    coordinator.ReportPageMounted();
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                MenuClosed,
                (KirieControlsMenuClosedPayload payload, CancellationToken _) =>
                {
                    coordinator.ReportClosed(payload.Action);
                    return Task.FromResult(new EmptyPayload());
                }));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(KirieControlsMenuAnchor))]
[JsonSerializable(typeof(KirieControlsMenuRequest))]
[JsonSerializable(typeof(KirieControlsMenuClosedPayload))]
[JsonSerializable(typeof(EmptyPayload))]
[JsonSerializable(typeof(string))]
internal sealed partial class KirieControlsMenuJsonContext : JsonSerializerContext;
