using Eventa;
using GdKirie.Tray;
using Godot;
using TrayMenu = GdKirie.Tray.Menu;

/// <summary>
/// Owns the AIRI system tray icon, its menu, and the main-window actions behind the menu.
/// Godot owns the tray so that the tray stays usable while the main renderer reloads.
/// The main renderer only supplies localized labels.
/// </summary>
internal sealed class TrayHost : IDisposable
{
    private const string MacOSIconPath = "res://src-godot/assets/tray-icon-macos.png";
    private const string DefaultIconPath = "res://icon.svg";
    private const string Tooltip = "Dahlia";
    private const int IconSize = 32;
    private const double MacOSIconScale = 2;
    private const double AlignmentDurationSeconds = 0.35;

    // These labels apply until the main renderer sends the translated labels.
    // The source of truth is packages/i18n/src/locales/en/tamagotchi/electron/tray.yaml.
    private static readonly TrayLabelsPayload DefaultLabels = new(
        Show: "Show",
        AdjustSizes: "Adjust sizes",
        RecommendedSize: "Recommended (450x600)",
        FullHeight: "Full Height",
        HalfHeight: "Half Height",
        FullScreen: "Full Screen",
        AlignTo: "Align to",
        Center: "Center",
        TopLeft: "Top Left",
        TopRight: "Top Right",
        BottomLeft: "Bottom Left",
        BottomRight: "Bottom Right",
        Settings: "Settings...",
        About: "About...",
        OpenInlay: "Open Inlay...",
        OpenWidgets: "Open Widgets...",
        OpenCaption: "Open Caption...",
        CaptionOverlay: "Caption Overlay",
        FollowWindow: "Follow window",
        ResetPosition: "Reset position",
        Devtools: "DevTools",
        TroubleshootBeatSync: "Troubleshoot BeatSync...",
        Quit: "Quit");

    private readonly Node _owner;
    private readonly Window _mainWindow;
    private readonly SettingsWindowManager _settings;
    private readonly AboutWindowManager _about;
    private readonly Action _quit;
    private readonly bool _isMacOS = OS.GetName() == "macOS";
    private readonly List<TrayObject> _objects = [];
    private readonly List<(MenuEntry Entry, Func<TrayLabelsPayload, string> Label)> _labels = [];
    private readonly List<MenuEntry> _rootOrder = [];
    private readonly Dictionary<string, Action> _actions = new(StringComparer.Ordinal);
    private readonly Dictionary<TrayWindowSizePreset, CheckMenuItem> _sizeItems = [];
    private readonly Dictionary<TrayWindowAlignment, CheckMenuItem> _alignmentItems = [];
    private readonly TrayIcon _tray;
    private readonly TrayEvents _events;
    private TrayMenu _menu = null!;
    private MenuItem _showItem = null!;
    private MenuItem _quitItem = null!;
    private MenuItem? _quickChatItem;
    private MenuItem? _terminalRestoreItem;
    private MenuItem? _companionItem;
    private MenuItem _inlayItem = null!;
    private MenuItem _widgetsItem = null!;
    private MenuItem _captionToggle = null!;
    private string _captionOpenLabel = DefaultLabels.OpenCaption;
    private string _captionCloseLabel = DefaultLabels.OpenCaption;
    private Func<bool>? _captionIsVisible;
    private Action? _captionToggleAction;
    private Submenu _captionOverlay = null!;
    private CheckMenuItem? _followItem;
    private Func<bool>? _captionIsFollowing;
    private Action<bool>? _captionSetFollow;
    private MenuItem? _beatSyncItem;
    private Tween? _alignmentTween;
    private Rect2I _checkedBounds;
    private int _checkedScreen = -1;

    /// <summary>
    /// Creates the native tray on Godot's main thread.
    /// Throws <see cref="TrayException"/> or <see cref="InvalidOperationException"/>
    /// when the platform has no usable tray.
    /// </summary>
    public TrayHost(
        Node owner,
        Window mainWindow,
        SettingsWindowManager settings,
        AboutWindowManager about,
        Action quit)
    {
        _owner = owner;
        _mainWindow = mainWindow;
        _settings = settings;
        _about = about;
        _quit = quit;

        try
        {
            var menu = BuildMenu();
            _tray = Track(new TrayIcon(new TrayOptions
            {
                Icon = _isMacOS ? null : LoadIcon(),
                IconAsTemplate = false,
                Menu = menu,
                Tooltip = Tooltip,
                MenuOnLeftClick = _isMacOS,
            }));
            if (_isMacOS)
            {
                ApplyMacOSIcon();
            }

            _events = new TrayEvents();
            _events.Menu += OnMenuEvent;
            _events.Tray += OnTrayEvent;
            RefreshChecks();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Replaces the menu labels with the labels that the main renderer translated.
    /// </summary>
    public void ApplyLabels(TrayLabelsPayload labels)
    {
        foreach (var (entry, label) in _labels)
        {
            entry.Text = label(labels);
        }
    }

    /// <summary>
    /// Updates the checked size and alignment items after the main window moves or resizes.
    /// </summary>
    public void Process()
    {
        if (CurrentBounds() != _checkedBounds || _mainWindow.CurrentScreen != _checkedScreen)
        {
            RefreshChecks();
        }
    }

    public void Dispose()
    {
        _alignmentTween?.Kill();
        _alignmentTween = null;
        _events?.Dispose();

        // The tray releases the menu first. The menu then releases its entries.
        for (var index = _objects.Count - 1; index >= 0; index--)
        {
            _objects[index].Dispose();
        }
    }

    private TrayMenu BuildMenu()
    {
        // The companion windows (quick chat, inlay, widgets, caption, beat-sync)
        // and the terminal restore hook do not exist in the Kirie host yet. Their
        // entries start disabled so the menu keeps the Electron layout; a later
        // Set* companion call replaces the placeholder with a working entry.
        _showItem = Item(labels => labels.Show, ShowMainWindow);
        _inlayItem = Item(labels => labels.OpenInlay, null);
        _widgetsItem = Item(labels => labels.OpenWidgets, null);
        _captionToggle = Item(labels => labels.OpenCaption, null);
        _followItem = Labeled(
            Track(new CheckMenuItem(new CheckMenuItemOptions(DefaultLabels.FollowWindow)
            {
                Enabled = false,
            })),
            labels => labels.FollowWindow);
        var resetItem = Item(labels => labels.ResetPosition, null);
        _captionOverlay = CreateSubmenu(
            labels => labels.CaptionOverlay,
            enabled: false,
            _followItem,
            resetItem);
        _quitItem = Item(labels => labels.Quit, _quit);

        List<MenuEntry> entries =
        [
            _showItem,
            Separator(),
            CreateSubmenu(
                labels => labels.AdjustSizes,
                enabled: true,
                SizeItem(TrayWindowSizePreset.Recommended, labels => labels.RecommendedSize),
                SizeItem(TrayWindowSizePreset.FullHeight, labels => labels.FullHeight),
                SizeItem(TrayWindowSizePreset.HalfHeight, labels => labels.HalfHeight),
                SizeItem(TrayWindowSizePreset.FullScreen, labels => labels.FullScreen)),
            CreateSubmenu(
                labels => labels.AlignTo,
                enabled: true,
                AlignmentItem(TrayWindowAlignment.Center, labels => labels.Center),
                Separator(),
                AlignmentItem(TrayWindowAlignment.TopLeft, labels => labels.TopLeft),
                AlignmentItem(TrayWindowAlignment.TopRight, labels => labels.TopRight),
                AlignmentItem(TrayWindowAlignment.BottomLeft, labels => labels.BottomLeft),
                AlignmentItem(TrayWindowAlignment.BottomRight, labels => labels.BottomRight)),
            Separator(),
            Item(labels => labels.Settings, () => _settings.Open(null)),
            Item(labels => labels.About, _about.Open),
            Separator(),
            _inlayItem,
            _widgetsItem,
            _captionToggle,
            _captionOverlay,
            Separator(),
        ];

        if (OS.IsDebugBuild())
        {
            entries.Add(Labeled(
                Track(PredefinedMenuItem.SectionHeader(DefaultLabels.Devtools)),
                labels => labels.Devtools));
            _beatSyncItem = Item(labels => labels.TroubleshootBeatSync, null);
            entries.Add(_beatSyncItem);
            entries.Add(Separator());
        }

        entries.Add(_quitItem);
        _menu = Track(new TrayMenu(new MenuOptions { Items = entries }));
        _rootOrder.AddRange(entries);
        return _menu;
    }

    /// <summary>
    /// Attaches the Dahlia quick-chat toggle as the first menu entry.
    /// Mirrors the conditional quick_chat entry in the Electron tray menu.
    /// The labels come from the caller because the frozen tray-label contracts
    /// carry no quick-chat text.
    /// </summary>
    public void SetQuickChatOpener(string label, Action open)
    {
        var item = Item(_ => label, open);
        if (_quickChatItem is null)
        {
            _menu.Prepend(item);
            _rootOrder.Insert(0, item);
        }
        else
        {
            ReplaceRootEntry(_quickChatItem, item);
        }

        _quickChatItem = item;
        GD.Print("[tray] Quick chat opener attached.");
    }

    /// <summary>
    /// Attaches the tray companion shell (the Dahlia Pocket popover by the
    /// tray icon) toggle after the quick-chat entry, mirroring the Electron
    /// tray menu's companion entry. The label comes from the caller because
    /// the frozen tray-label contracts carry no shell text.
    /// </summary>
    public void SetCompanionShellOpener(string label, Action toggle)
    {
        var item = Item(_ => label, toggle);
        if (_companionItem is not null)
        {
            ReplaceRootEntry(_companionItem, item);
        }
        else if (_quickChatItem is not null)
        {
            var index = _rootOrder.IndexOf(_quickChatItem) + 1;
            _menu.Insert(index, item);
            _rootOrder.Insert(index, item);
        }
        else
        {
            var index = _rootOrder.IndexOf(_showItem);
            _menu.Insert(index, item);
            _rootOrder.Insert(index, item);
        }

        _companionItem = item;
        GD.Print("[tray] Companion shell opener attached.");
    }

    /// <summary>
    /// Attaches the terminal approval restore entry after Show.
    /// Mirrors the terminal.restore entry in the Electron tray menu.
    /// </summary>
    public void SetTerminalRestore(string label, Action restore)
    {
        var item = Item(_ => label, restore);
        if (_terminalRestoreItem is null)
        {
            var index = _rootOrder.IndexOf(_showItem) + 1;
            _menu.Insert(index, item);
            _rootOrder.Insert(index, item);
        }
        else
        {
            ReplaceRootEntry(_terminalRestoreItem, item);
        }

        _terminalRestoreItem = item;
        GD.Print("[tray] Terminal restore attached.");
    }

    /// <summary>
    /// Replaces the disabled inlay placeholder with a working opener.
    /// </summary>
    public void SetInlayOpener(string label, Action open)
    {
        var item = Item(_ => label, open);
        ReplaceRootEntry(_inlayItem, item);
        _inlayItem = item;
        GD.Print("[tray] Inlay opener attached.");
    }

    /// <summary>
    /// Replaces the disabled widgets placeholder with a working opener.
    /// </summary>
    public void SetWidgetsOpener(string label, Action open)
    {
        var item = Item(_ => label, open);
        ReplaceRootEntry(_widgetsItem, item);
        _widgetsItem = item;
        GD.Print("[tray] Widgets opener attached.");
    }

    /// <summary>
    /// Replaces the disabled caption entries with working controls.
    /// Mirrors the caption toggle and caption-overlay submenu in Electron.
    /// The setters stay synchronous so the native click handler never leaves
    /// the Godot main thread; bridge async work with fire-and-forget tasks
    /// before calling these hooks.
    /// </summary>
    public void SetCaptionControls(
        string openLabel,
        string closeLabel,
        Func<bool> isVisible,
        Action toggle,
        string overlayLabel,
        string followLabel,
        Func<bool> isFollowing,
        Action<bool> setFollow,
        string resetLabel,
        Action resetPosition)
    {
        _captionOpenLabel = openLabel;
        _captionCloseLabel = closeLabel;
        _captionIsVisible = isVisible;
        _captionToggleAction = toggle;
        _captionIsFollowing = isFollowing;
        _captionSetFollow = setFollow;

        var toggleItem = Track(new MenuItem(new MenuItemOptions(CurrentCaptionLabel())
        {
            Enabled = true,
        }));
        _labels.Add((toggleItem, _ => CurrentCaptionLabel()));
        _actions[toggleItem.Id] = ToggleCaption;
        ReplaceRootEntry(_captionToggle, toggleItem);
        _captionToggle = toggleItem;

        var followItem = Labeled(
            Track(new CheckMenuItem(new CheckMenuItemOptions(followLabel)
            {
                Enabled = true,
                Checked = isFollowing(),
            })),
            _ => followLabel);
        _actions[followItem.Id] = () => FollowClicked(followItem);
        var resetItem = Item(_ => resetLabel, resetPosition);
        var overlay = Labeled(
            Track(new Submenu(new SubmenuOptions(overlayLabel)
            {
                Enabled = true,
                Items = [followItem, resetItem],
            })),
            _ => overlayLabel);
        ReplaceRootEntry(_captionOverlay, overlay);
        _captionOverlay = overlay;
        _followItem = followItem;
        GD.Print("[tray] Caption controls attached.");
    }

    /// <summary>
    /// Replaces the disabled BeatSync troubleshooter placeholder, or inserts the
    /// entry before Quit when the debug-only section is absent.
    /// </summary>
    public void SetBeatSyncOpener(string label, Action open)
    {
        var item = Item(_ => label, open);
        if (_beatSyncItem is not null)
        {
            ReplaceRootEntry(_beatSyncItem, item);
        }
        else
        {
            var index = _rootOrder.IndexOf(_quitItem);
            _menu.Insert(index, item);
            _rootOrder.Insert(index, item);
        }

        _beatSyncItem = item;
        GD.Print("[tray] BeatSync troubleshooter attached.");
    }

    private void ToggleCaption()
    {
        try
        {
            _captionToggleAction?.Invoke();
        }
        catch (Exception error)
        {
            GD.Print($"[tray] Caption toggle failed: {error.Message}.");
        }

        RefreshCaptionToggle();
        RefreshChecks();
    }

    private void FollowClicked(CheckMenuItem item)
    {
        try
        {
            _captionSetFollow?.Invoke(item.Checked);
        }
        catch (Exception error)
        {
            GD.Print($"[tray] Caption follow update failed: {error.Message}.");
        }

        RefreshChecks();
    }

    private void RefreshCaptionToggle()
    {
        if (_captionIsVisible is not null)
        {
            _captionToggle.Text = CurrentCaptionLabel();
        }
    }

    private string CurrentCaptionLabel() =>
        (_captionIsVisible?.Invoke() ?? false) ? _captionCloseLabel : _captionOpenLabel;

    private void ReplaceRootEntry(MenuEntry oldEntry, MenuEntry entry)
    {
        var index = _rootOrder.IndexOf(oldEntry);
        if (index < 0)
        {
            _menu.Append(entry);
            _rootOrder.Add(entry);
            RemoveLabels(oldEntry);
            return;
        }

        _menu.Remove(oldEntry);
        _menu.Insert(index, entry);
        _rootOrder[index] = entry;
        RemoveLabels(oldEntry);
        _objects.Remove(oldEntry);
        oldEntry.Dispose();
    }

    private void RemoveLabels(MenuEntry entry)
    {
        _labels.RemoveAll(pair => ReferenceEquals(pair.Entry, entry));
    }

    private MenuItem Item(Func<TrayLabelsPayload, string> label, Action? action)
    {
        var item = Labeled(
            Track(new MenuItem(new MenuItemOptions(label(DefaultLabels))
            {
                Enabled = action is not null,
            })),
            label);
        if (action is not null)
        {
            _actions[item.Id] = action;
        }

        return item;
    }

    private CheckMenuItem SizeItem(
        TrayWindowSizePreset preset,
        Func<TrayLabelsPayload, string> label)
    {
        var item = Labeled(
            Track(new CheckMenuItem(new CheckMenuItemOptions(label(DefaultLabels)))),
            label);
        _sizeItems[preset] = item;
        _actions[item.Id] = () => ApplySizePreset(preset);
        return item;
    }

    private CheckMenuItem AlignmentItem(
        TrayWindowAlignment alignment,
        Func<TrayLabelsPayload, string> label)
    {
        var item = Labeled(
            Track(new CheckMenuItem(new CheckMenuItemOptions(label(DefaultLabels)))),
            label);
        _alignmentItems[alignment] = item;
        _actions[item.Id] = () => AlignMainWindow(alignment);
        return item;
    }

    private Submenu CreateSubmenu(
        Func<TrayLabelsPayload, string> label,
        bool enabled,
        params MenuEntry[] items)
    {
        return Labeled(
            Track(new Submenu(new SubmenuOptions(label(DefaultLabels))
            {
                Enabled = enabled,
                Items = items,
            })),
            label);
    }

    private PredefinedMenuItem Separator()
    {
        return Track(PredefinedMenuItem.Separator());
    }

    private T Track<T>(T trayObject) where T : TrayObject
    {
        _objects.Add(trayObject);
        return trayObject;
    }

    private T Labeled<T>(T entry, Func<TrayLabelsPayload, string> label) where T : MenuEntry
    {
        _labels.Add((entry, label));
        return entry;
    }

    private static IconSource LoadIcon()
    {
        return new IconSource.Rgba(LoadIconPixels(DefaultIconPath), IconSize, IconSize);
    }

    // NOTICE:
    // Pass the 2x icon scale directly to KirieTrayIcon so macOS draws a 16pt icon.
    // GdKirie.Tray 0.15.0 does not expose Scale on IconSource.Rgba yet.
    // Source: https://github.com/tauri-apps/tray-icon/pull/391
    // Remove after tray-icon merges PR #391 and GdKirie.Tray publishes a new release.
    private void ApplyMacOSIcon()
    {
        var native = GodotObject.InstanceFromId(_tray.InstanceId)
            ?? throw new InvalidOperationException("The native tray icon is missing.");
        using var icon = new Godot.Collections.Dictionary
        {
            ["kind"] = "rgba",
            ["rgba"] = LoadIconPixels(MacOSIconPath),
            ["width"] = IconSize,
            ["height"] = IconSize,
            ["scale"] = MacOSIconScale,
        };
        using var result = native.Call("set_icon", Variant.From(icon), true);
        using var reply = result.AsGodotDictionary();
        if (!reply["ok"].AsBool())
        {
            using var errorValue = reply["error"];
            using var error = errorValue.AsGodotDictionary();
            throw new TrayException(error["code"].AsString(), error["message"].AsString());
        }
    }

    private static byte[] LoadIconPixels(string path)
    {
        var texture = ResourceLoader.Load<Texture2D>(path)
            ?? throw new InvalidOperationException($"The tray icon is missing: {path}");
        var image = texture.GetImage()
            ?? throw new InvalidOperationException($"The tray icon has no image: {path}");
        image.Resize(IconSize, IconSize, Image.Interpolation.Lanczos);
        image.Convert(Image.Format.Rgba8);
        return image.GetData();
    }

    private void OnMenuEvent(string id)
    {
        if (!_actions.TryGetValue(id, out var action))
        {
            return;
        }

        action();

        // Native check items toggle on click. Restore the state that the geometry describes.
        RefreshCaptionToggle();
        RefreshChecks();
    }

    private void OnTrayEvent(TrayIconEvent trayEvent)
    {
        if (trayEvent.Id != _tray.Id)
        {
            return;
        }

        // The Electron tray opens the menu with a left click on macOS and
        // shows the main window with a left click on other platforms.
        var showsMainWindow = _isMacOS
            ? trayEvent.Type == TrayIconEventKind.DoubleClick
            : trayEvent.Type == TrayIconEventKind.Click
                && trayEvent.Button == TrayMouseButton.Left
                && trayEvent.ButtonState == TrayMouseButtonState.Up;
        if (showsMainWindow)
        {
            ShowMainWindow();
        }
    }

    private void ShowMainWindow()
    {
        RestoreMainWindow();
        _mainWindow.Show();
        _mainWindow.GrabFocus();
    }

    // A minimized window reports stale geometry and can ignore new bounds.
    // Restore it before a size or alignment item reads or writes its bounds.
    private void RestoreMainWindow()
    {
        if (_mainWindow.Mode == Window.ModeEnum.Minimized)
        {
            _mainWindow.Mode = Window.ModeEnum.Windowed;
        }
    }

    private void ApplySizePreset(TrayWindowSizePreset preset)
    {
        StopAlignment();
        RestoreMainWindow();
        var workArea = CurrentWorkArea();
        var bounds = TrayWindowGeometry.ResolveAnchoredBounds(
            CurrentBounds(),
            TrayWindowGeometry.ResolvePresetSize(
                preset,
                workArea,
                DesktopWindowSizing.GetDisplayScale(_mainWindow)),
            workArea);
        _mainWindow.Position = bounds.Position;
        _mainWindow.Size = bounds.Size;
        _mainWindow.Show();
    }

    private void AlignMainWindow(TrayWindowAlignment alignment)
    {
        StopAlignment();
        RestoreMainWindow();
        var target = TrayWindowGeometry.ResolveAlignedPosition(
            alignment,
            CurrentWorkArea(),
            _mainWindow.Size);
        _alignmentTween = _owner.CreateTween();
        _alignmentTween
            .TweenProperty(
                _mainWindow,
                Window.PropertyName.Position.ToString(),
                target,
                AlignmentDurationSeconds)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
        _mainWindow.Show();
    }

    private void StopAlignment()
    {
        _alignmentTween?.Kill();
        _alignmentTween = null;
    }

    private void RefreshChecks()
    {
        var bounds = CurrentBounds();
        var workArea = CurrentWorkArea();
        var displayScale = DesktopWindowSizing.GetDisplayScale(_mainWindow);
        _checkedBounds = bounds;
        _checkedScreen = _mainWindow.CurrentScreen;

        foreach (var (preset, item) in _sizeItems)
        {
            item.Checked = TrayWindowGeometry.IsSizeMatch(
                bounds.Size,
                TrayWindowGeometry.ResolvePresetSize(preset, workArea, displayScale));
        }

        foreach (var (alignment, item) in _alignmentItems)
        {
            item.Checked = TrayWindowGeometry.IsPositionMatch(
                bounds.Position,
                TrayWindowGeometry.ResolveAlignedPosition(alignment, workArea, bounds.Size));
        }

        if (_followItem is not null && _captionIsFollowing is not null)
        {
            _followItem.Checked = _captionIsFollowing();
        }
    }

    private Rect2I CurrentBounds()
    {
        return new Rect2I(_mainWindow.Position, _mainWindow.Size);
    }

    private Rect2I CurrentWorkArea()
    {
        return DisplayServer.ScreenGetUsableRect(_mainWindow.CurrentScreen);
    }
}
