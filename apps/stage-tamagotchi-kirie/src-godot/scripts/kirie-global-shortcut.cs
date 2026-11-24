using System.Runtime.InteropServices;
using Eventa;
using Godot;

/// <summary>
/// Global shortcut parity for the Kirie host: accelerator parsing and
/// formatting, same-combination detection, the renderer/main binding registry
/// with owner release, and the key-up driver gate. A port of Electron's
/// <c>src/main/services/electron/global-shortcut.ts</c> and
/// <c>global-shortcut-uiohook.ts</c>.
///
/// Differences from Electron:
/// - Electron registers press-only bindings with the OS
///   (<c>globalShortcut</c>) and key-up bindings through libuiohook. Kirie
///   registers press bindings with <c>RegisterHotKey</c> on Windows (see
///   <see cref="KirieWindowsHotKeyDriver"/>); other platforms report
///   <c>unsupported</c> for now, and key-up bindings on any platform report
///   <c>unsupported</c> until a low-level hook lands. The registry,
///   conflict, and ownership semantics are identical either way.
/// - The uiohook auto-repeat suppression (one <c>down</c> per physical press
///   until the matching <c>up</c>) is kept as <see cref="KirieKeyPressTracker"/>.
/// - Native Wayland sessions and macOS without Accessibility trust refuse with
///   <c>unsupported</c> and <c>denied</c> respectively, matching the uiohook
///   driver.
/// </summary>
internal static class KirieShortcutFailureReasons
{
    public const string Conflict = "conflict";
    public const string DuplicateId = "duplicate-id";
    public const string Denied = "denied";
    public const string Unsupported = "unsupported";
    public const string Invalid = "invalid";
}

internal sealed record KirieShortcutAccelerator(string[] Modifiers, string Key);

internal sealed record KirieShortcutBinding(
    string Id,
    KirieShortcutAccelerator Accelerator,
    string Scope,
    bool ReceiveKeyUps = false,
    string? Description = null);

internal sealed record KirieShortcutRegistrationResult(
    string Id,
    bool Ok,
    string? Reason = null,
    KirieShortcutAccelerator? ActualAccelerator = null);

internal sealed record KirieShortcutTriggerPayload(string Id, string Phase);

internal static class KirieShortcutEvents
{
    public static readonly InvokeEventDefinition<KirieShortcutRegistrationResult, KirieShortcutBinding> Register =
        new("eventa:invoke:electron:shortcut:register");

    public static readonly InvokeEventDefinition<EmptyPayload, KirieShortcutUnregisterPayload> Unregister =
        new("eventa:invoke:electron:shortcut:unregister");

    public static readonly InvokeEventDefinition<EmptyPayload, EmptyPayload> UnregisterAll =
        new("eventa:invoke:electron:shortcut:unregister-all");

    public static readonly InvokeEventDefinition<KirieShortcutBinding[], EmptyPayload> List =
        new("eventa:invoke:electron:shortcut:list");

    public static readonly EventDefinition<KirieShortcutTriggerPayload> Triggered =
        new("eventa:event:electron:shortcut:triggered");
}

internal sealed record KirieShortcutUnregisterPayload(string Id);

/// <summary>
/// Accelerator parsing, validation, and serialization. A port of
/// <c>@proj-airi/stage-shared/global-shortcut/accelerators.ts</c>: the same
/// canonical modifier order, Electron tokens, key overrides, and modifier
/// aliases, so Kirie accepts the same binding strings as Electron.
/// </summary>
internal static class KirieShortcutAccelerators
{
    public static readonly string[] CanonicalModifierOrder =
    [
        "cmd-or-ctrl", "cmd", "ctrl", "alt", "shift", "super",
    ];

    private static readonly Dictionary<string, string> ElectronModifierTokens = new(StringComparer.Ordinal)
    {
        ["cmd-or-ctrl"] = "CmdOrCtrl",
        ["cmd"] = "Cmd",
        ["ctrl"] = "Ctrl",
        ["alt"] = "Alt",
        ["shift"] = "Shift",
        ["super"] = "Super",
    };

    private static readonly Dictionary<string, string> ModifierAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mod"] = "cmd-or-ctrl",
        ["cmdorctrl"] = "cmd-or-ctrl",
        ["commandorcontrol"] = "cmd-or-ctrl",
        ["cmd"] = "cmd",
        ["command"] = "command",
        ["ctrl"] = "ctrl",
        ["control"] = "ctrl",
        ["alt"] = "alt",
        ["option"] = "alt",
        ["shift"] = "shift",
        ["super"] = "super",
    };

    private static readonly Dictionary<string, string> ElectronKeyOverrides = new(StringComparer.Ordinal)
    {
        ["ArrowUp"] = "Up",
        ["ArrowDown"] = "Down",
        ["ArrowLeft"] = "Left",
        ["ArrowRight"] = "Right",
        ["Escape"] = "Esc",
        ["Backquote"] = "`",
        ["Minus"] = "-",
        ["Equal"] = "=",
        ["BracketLeft"] = "[",
        ["BracketRight"] = "]",
        ["Backslash"] = "\\",
        ["Semicolon"] = ";",
        ["Quote"] = "'",
        ["Comma"] = ",",
        ["Period"] = ".",
        ["Slash"] = "/",
    };

    private static readonly Dictionary<string, string> KeyAliases = new(StringComparer.Ordinal)
    {
        ["Up"] = "ArrowUp",
        ["Down"] = "ArrowDown",
        ["Left"] = "ArrowLeft",
        ["Right"] = "ArrowRight",
        ["Esc"] = "Escape",
        ["Return"] = "Enter",
        ["Spacebar"] = "Space",
    };

    /// <summary>
    /// Parses a <c>+</c>-joined accelerator string into its canonical form.
    /// Whitespace is tolerated; modifier tokens are case-insensitive; single
    /// letters, digits, and Electron punctuation are accepted as shorthand.
    /// </summary>
    public static KirieShortcutAccelerator Parse(string input)
    {
        var trimmed = input.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Invalid accelerator: empty string.", nameof(input));
        }

        var modifiers = new List<string>();
        string? key = null;
        foreach (var raw in trimmed.Split('+'))
        {
            var token = raw.Trim();
            if (token.Length == 0)
            {
                throw new ArgumentException($"Invalid accelerator \"{input}\": empty token.", nameof(input));
            }

            if (ModifierAliases.TryGetValue(token, out var modifier))
            {
                if (modifier == "command")
                {
                    modifier = "cmd";
                }

                if (modifiers.Contains(modifier))
                {
                    throw new ArgumentException($"Invalid accelerator \"{input}\": duplicate modifier \"{modifier}\".", nameof(input));
                }

                modifiers.Add(modifier);
                continue;
            }

            if (key is not null)
            {
                throw new ArgumentException($"Invalid accelerator \"{input}\": multiple non-modifier keys (\"{key}\", \"{token}\").", nameof(input));
            }

            key = NormalizeKeyToken(token);
        }

        if (key is null)
        {
            throw new ArgumentException($"Invalid accelerator \"{input}\": no key token.", nameof(input));
        }

        return new KirieShortcutAccelerator([.. modifiers], key);
    }

    public static bool IsValid(string input)
    {
        try
        {
            Parse(input);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Serializes to Electron's accelerator string, suitable for logging and
    /// for comparing against Electron-registered bindings.
    /// </summary>
    public static string FormatElectronAccelerator(KirieShortcutAccelerator accelerator)
    {
        var tokens = CanonicalModifiers(accelerator.Modifiers)
            .Select(modifier => ElectronModifierTokens[modifier])
            .ToList();
        tokens.Add(ToElectronKey(accelerator.Key));
        return string.Join('+', tokens);
    }

    /// <summary>
    /// Whether two accelerators match the same physical key combination.
    /// <c>cmd-or-ctrl</c> resolves to Cmd on macOS and Ctrl elsewhere;
    /// <c>cmd</c> and <c>super</c> both mean the Meta key, as in the uiohook
    /// driver. A port of <c>isSameKeyCombination</c>.
    /// </summary>
    public static bool IsSameKeyCombination(
        KirieShortcutAccelerator left,
        KirieShortcutAccelerator right,
        bool isMacOS)
    {
        if (!StringComparer.Ordinal.Equals(left.Key, right.Key))
        {
            return false;
        }

        return PhysicalModifiers(left, isMacOS) == PhysicalModifiers(right, isMacOS);
    }

    private static string PhysicalModifiers(KirieShortcutAccelerator accelerator, bool isMacOS)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var modifier in accelerator.Modifiers)
        {
            switch (modifier)
            {
                case "cmd-or-ctrl":
                    keys.Add(isMacOS ? "meta" : "ctrl");
                    break;
                case "cmd":
                case "super":
                    keys.Add("meta");
                    break;
                default:
                    keys.Add(modifier);
                    break;
            }
        }

        return string.Join('+', keys);
    }

    private static string[] CanonicalModifiers(IEnumerable<string> modifiers)
    {
        var set = new HashSet<string>(modifiers, StringComparer.Ordinal);
        return CanonicalModifierOrder.Where(set.Contains).ToArray();
    }

    private static string ToElectronKey(string key)
    {
        if (key.StartsWith("Key", StringComparison.Ordinal) && key.Length == 4)
        {
            return key[3..];
        }

        if (key.StartsWith("Digit", StringComparison.Ordinal) && key.Length == 6)
        {
            return key[5..];
        }

        if (ElectronKeyOverrides.TryGetValue(key, out var overridden))
        {
            return overridden;
        }

        return key;
    }

    private static string NormalizeKeyToken(string token)
    {
        if (IsKnownKey(token))
        {
            return token;
        }

        if (KeyAliases.TryGetValue(token, out var aliased))
        {
            return aliased;
        }

        foreach (var (key, electron) in ElectronKeyOverrides)
        {
            if (electron.Length == 1 && electron == token)
            {
                return key;
            }
        }

        if (token.Length == 1 && char.IsAsciiLetter(token[0]))
        {
            return $"Key{char.ToUpperInvariant(token[0])}";
        }

        if (token.Length == 1 && char.IsAsciiDigit(token[0]))
        {
            return $"Digit{token[0]}";
        }

        throw new ArgumentException($"Invalid accelerator: unknown key \"{token}\".");
    }

    internal static bool IsKnownKey(string key)
    {
        if ((key.StartsWith("Key", StringComparison.Ordinal) && key.Length == 4 && char.IsAsciiLetter(key[3]))
            || (key.StartsWith("Digit", StringComparison.Ordinal) && key.Length == 6 && char.IsAsciiDigit(key[5]))
            || (key.StartsWith("F", StringComparison.Ordinal) && key.Length > 1 && int.TryParse(key[1..], out var function) && function is >= 1 and <= 24))
        {
            return true;
        }

        return key is "Space" or "Tab" or "Enter" or "Escape" or "Backspace"
            or "Delete" or "Insert" or "ArrowUp" or "ArrowDown" or "ArrowLeft"
            or "ArrowRight" or "Home" or "End" or "PageUp" or "PageDown"
            or "Backquote" or "Minus" or "Equal" or "BracketLeft" or "BracketRight"
            or "Backslash" or "Semicolon" or "Quote" or "Comma" or "Period" or "Slash";
    }
}

/// <summary>
/// Auto-repeat suppression for hold bindings: the OS may deliver repeated
/// key-down while the key stays physically held. Emit one <c>down</c> per
/// physical press until the matching key-up clears the flag. A port of the
/// uiohook driver's <c>pressed</c> flag.
/// </summary>
internal sealed class KirieKeyPressTracker
{
    private readonly HashSet<string> _pressed = new(StringComparer.Ordinal);

    /// <summary>Whether this key-down starts a new physical press.</summary>
    public bool Press(string bindingId)
    {
        return _pressed.Add(bindingId);
    }

    /// <summary>Whether this key-up completes a press that is still held.</summary>
    public bool Release(string bindingId)
    {
        return _pressed.Remove(bindingId);
    }
}

/// <summary>
/// The platform gates for global shortcut registration. A port of the uiohook
/// driver's refusal paths: native Wayland cannot observe global keys, and
/// macOS needs Accessibility trust for the low-level hook.
/// </summary>
internal static class KirieGlobalShortcutPolicy
{
    public static bool IsNativeWayland(bool isLinux, string? sessionType)
    {
        return isLinux && StringComparer.OrdinalIgnoreCase.Equals(sessionType, "wayland");
    }

    /// <summary>
    /// The refusal reason for this binding on this platform, or null when the
    /// host may attempt registration. Electron's <c>globalShortcut</c> cannot
    /// deliver key releases, so key-up bindings are <c>unsupported</c> on the
    /// press-only path; only a low-level hook driver may take them.
    /// </summary>
    public static string? RefusalReason(
        KirieShortcutBinding binding,
        bool keyUpDriverAvailable,
        bool isLinux,
        string? sessionType,
        bool isMacOS,
        bool macAccessibilityTrusted)
    {
        if (string.IsNullOrWhiteSpace(binding.Id) || binding.Accelerator is null)
        {
            return KirieShortcutFailureReasons.Invalid;
        }

        if (IsNativeWayland(isLinux, sessionType))
        {
            return KirieShortcutFailureReasons.Unsupported;
        }

        if (isMacOS && !macAccessibilityTrusted)
        {
            return KirieShortcutFailureReasons.Denied;
        }

        if (binding.ReceiveKeyUps && !keyUpDriverAvailable)
        {
            return KirieShortcutFailureReasons.Unsupported;
        }

        return null;
    }
}

internal enum KirieShortcutDriverKind
{
    Press,
    KeyUp,
}

internal sealed record KirieShortcutEntry(
    KirieShortcutBinding Binding,
    string Owner,
    KirieShortcutDriverKind Driver,
    string ElectronAccelerator);

/// <summary>
/// The binding registry: renderer-owned bindings per window context,
/// main-owned bindings (such as Spotlight) that survive renderer resets, and
/// the cross-driver conflict check. A port of
/// <c>setupGlobalShortcutService</c>'s <c>active</c>/<c>owners</c> maps.
/// Main-owned bindings live without a renderer context; a closed window
/// releases its bindings so they stop blocking their key combination.
/// </summary>
internal sealed class KirieGlobalShortcutRegistry
{
    public const string MainOwner = "main";

    private readonly Dictionary<string, KirieShortcutEntry> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
    private readonly HashSet<string> _contexts = new(StringComparer.Ordinal);

    public int Count => _active.Count;

    public void AddContext(string contextKey)
    {
        _contexts.Add(contextKey);
    }

    public bool HasContext(string contextKey)
    {
        return _contexts.Contains(contextKey);
    }

    /// <summary>
    /// Registers a renderer-owned binding. Returns a duplicate-id failure when
    /// the id is taken, and a conflict failure when another binding already
    /// uses the key combination.
    /// </summary>
    public KirieShortcutRegistrationResult Register(
        string contextKey,
        KirieShortcutBinding binding,
        bool isMacOS,
        KirieShortcutDriverKind driver = KirieShortcutDriverKind.Press)
    {
        if (_active.ContainsKey(binding.Id))
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.DuplicateId);
        }

        if (UsedByAnotherBinding(binding, isMacOS))
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Conflict);
        }

        _contexts.Add(contextKey);
        _active[binding.Id] = new KirieShortcutEntry(
            binding,
            contextKey,
            driver,
            KirieShortcutAccelerators.FormatElectronAccelerator(binding.Accelerator));
        _owners[binding.Id] = contextKey;
        return new KirieShortcutRegistrationResult(binding.Id, true);
    }

    /// <summary>
    /// Registers a main-owned shortcut that stays live without a renderer
    /// context. Renderer resets must not drop it; rebinding the same id
    /// replaces the accelerator.
    /// </summary>
    public KirieShortcutRegistrationResult RegisterMain(KirieShortcutBinding binding, bool isMacOS)
    {
        if (_active.TryGetValue(binding.Id, out var existing) && existing.Owner != MainOwner)
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.DuplicateId);
        }

        if (UsedByAnotherBinding(binding, isMacOS))
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Conflict);
        }

        _active[binding.Id] = new KirieShortcutEntry(
            binding,
            MainOwner,
            KirieShortcutDriverKind.Press,
            KirieShortcutAccelerators.FormatElectronAccelerator(binding.Accelerator));
        _owners.Remove(binding.Id);
        return new KirieShortcutRegistrationResult(binding.Id, true);
    }

    /// <summary>
    /// Unregisters a renderer binding. Main-owned bindings survive renderer
    /// resets, matching Electron's <c>unregisterAll</c>.
    /// </summary>
    public bool Unregister(string id)
    {
        if (!_active.TryGetValue(id, out var entry) || entry.Owner == MainOwner)
        {
            return false;
        }

        ReleaseEntry(id);
        return true;
    }

    public void UnregisterAll(bool includeMainOwned = false)
    {
        foreach (var (id, entry) in _active.ToArray())
        {
            if (!includeMainOwned && entry.Owner == MainOwner)
            {
                continue;
            }

            ReleaseEntry(id);
        }
    }

    /// <summary>
    /// Releases every binding of a closed window. A binding of a closed
    /// window has no listener left, and would otherwise block its key
    /// combination for other windows.
    /// </summary>
    public void ReleaseOwner(string contextKey)
    {
        _contexts.Remove(contextKey);
        foreach (var (id, owner) in _owners.ToArray())
        {
            if (owner == contextKey)
            {
                ReleaseEntry(id);
            }
        }
    }

    public IReadOnlyList<KirieShortcutBinding> List()
    {
        return _active.Values.Select(entry => entry.Binding).ToList();
    }

    public bool TryGet(string id, out KirieShortcutEntry? entry)
    {
        return _active.TryGetValue(id, out entry);
    }

    private bool UsedByAnotherBinding(KirieShortcutBinding binding, bool isMacOS)
    {
        foreach (var (id, entry) in _active)
        {
            if (id != binding.Id
                && KirieShortcutAccelerators.IsSameKeyCombination(entry.Binding.Accelerator, binding.Accelerator, isMacOS))
            {
                return true;
            }
        }

        return false;
    }

    private void ReleaseEntry(string id)
    {
        _active.Remove(id);
        _owners.Remove(id);
    }
}

/// <summary>
/// Press-only global hotkeys on Windows via <c>RegisterHotKey</c>. Modifiers
/// map like the uiohook driver: Cmd/Super surface through the Windows key,
/// <c>cmd-or-ctrl</c> resolves to Ctrl off macOS.
/// </summary>
internal sealed class KirieWindowsHotKeyDriver : IDisposable
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;

    private readonly nint _windowHandle;
    private readonly Action<string> _onTriggered;
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private int _nextId = 1;
    private bool _disposed;

    public KirieWindowsHotKeyDriver(nint windowHandle, Action<string> onTriggered)
    {
        _windowHandle = windowHandle;
        _onTriggered = onTriggered;
    }

    public static bool IsSupported => OperatingSystem.IsWindows();

    public KirieShortcutRegistrationResult TryRegister(KirieShortcutBinding binding)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!OperatingSystem.IsWindows())
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Unsupported);
        }

        if (!TryResolve(binding.Accelerator, out var modifiers, out var virtualKey))
        {
            GD.PushWarning($"Kirie: no Windows key mapping for \"{binding.Accelerator.Key}\".");
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Unsupported);
        }

        var id = _nextId++;
        if (!RegisterHotKey(_windowHandle, id, modifiers, virtualKey))
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Conflict);
        }

        _ids[binding.Id] = id;
        return new KirieShortcutRegistrationResult(binding.Id, true);
    }

    public void Unregister(string id)
    {
        if (_ids.Remove(id, out var hotKeyId) && OperatingSystem.IsWindows())
        {
            UnregisterHotKey(_windowHandle, hotKeyId);
        }
    }

    /// <summary>
    /// Delivers a <c>WM_HOTKEY</c> arrival to the service. The Windows message
    /// pump bridge (see the coordinator wiring snippet) calls this; until it
    /// lands, triggers only fire through simulation.
    /// </summary>
    internal void FireTriggered(string bindingId)
    {
        if (_ids.ContainsKey(bindingId))
        {
            _onTriggered(bindingId);
        }
    }

    internal static bool TryResolve(KirieShortcutAccelerator accelerator, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        foreach (var modifier in accelerator.Modifiers)
        {
            switch (modifier)
            {
                case "cmd-or-ctrl":
                case "ctrl":
                    modifiers |= ModControl;
                    break;
                case "cmd":
                case "super":
                    modifiers |= ModWin;
                    break;
                case "alt":
                    modifiers |= ModAlt;
                    break;
                case "shift":
                    modifiers |= ModShift;
                    break;
                default:
                    return false;
            }
        }

        return TryResolveKey(accelerator.Key, out virtualKey);
    }

    internal static bool TryResolveKey(string key, out uint virtualKey)
    {
        if (key.StartsWith("Key", StringComparison.Ordinal) && key.Length == 4 && char.IsAsciiLetter(key[3]))
        {
            virtualKey = char.ToUpperInvariant(key[3]);
            return true;
        }

        if (key.StartsWith("Digit", StringComparison.Ordinal) && key.Length == 6 && char.IsAsciiDigit(key[5]))
        {
            virtualKey = key[5];
            return true;
        }

        if (key.StartsWith("F", StringComparison.Ordinal)
            && int.TryParse(key[1..], out var function)
            && function is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x6F + function);
            return true;
        }

        virtualKey = key switch
        {
            "Space" => 0x20,
            "Tab" => 0x09,
            "Enter" => 0x0D,
            "Escape" => 0x1B,
            "Backspace" => 0x08,
            "Delete" => 0x2E,
            "Insert" => 0x2D,
            "ArrowUp" => 0x26,
            "ArrowDown" => 0x28,
            "ArrowLeft" => 0x25,
            "ArrowRight" => 0x27,
            "Home" => 0x24,
            "End" => 0x23,
            "PageUp" => 0x21,
            "PageDown" => 0x22,
            _ => 0,
        };
        return virtualKey != 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OperatingSystem.IsWindows())
        {
            foreach (var id in _ids.Values)
            {
                UnregisterHotKey(_windowHandle, id);
            }
        }

        _ids.Clear();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}

/// <summary>
/// Answers the renderer's shortcut calls and broadcasts triggers. Renderer
/// bindings are owned by their window context; a closed window releases its
/// bindings. Main-owned shortcuts (such as Spotlight) stay live without a
/// renderer context and survive renderer resets. Each registration first runs
/// the platform gates in <see cref="KirieGlobalShortcutPolicy"/>, then the
/// press driver; key-up bindings report <c>unsupported</c> until a low-level
/// hook driver lands.
///
/// NOTE: delivering <c>WM_HOTKEY</c> to the driver needs a Windows message
/// pump bridge that Godot does not provide; see the coordinator wiring
/// snippet. Until it lands, registrations are tracked and answered, but
/// triggers only fire through <see cref="SimulateTrigger"/> (tests) or a
/// future pump.
/// </summary>
internal sealed class KirieGlobalShortcutService : IDisposable
{
    private readonly KirieGlobalShortcutRegistry _registry = new();
    private readonly KirieWindowsHotKeyDriver? _driver;
    private readonly Func<bool> _isMacOS;
    private readonly Func<bool> _isLinux;
    private readonly Func<string?> _sessionType;
    private readonly Func<bool> _macAccessibilityTrusted;
    private readonly HashSet<string> _hookBindings = new(StringComparer.Ordinal);
    private bool _disposed;

    public KirieGlobalShortcutService(
        nint windowHandle,
        Func<bool>? isMacOS = null,
        Func<bool>? isLinux = null,
        Func<string?>? sessionType = null,
        Func<bool>? macAccessibilityTrusted = null)
    {
        _driver = KirieWindowsHotKeyDriver.IsSupported
            ? new KirieWindowsHotKeyDriver(windowHandle, id => Triggered?.Invoke(id, "down"))
            : null;
        _isMacOS = isMacOS ?? (Func<bool>)(() => System.OperatingSystem.IsMacOS());
        _isLinux = isLinux ?? (Func<bool>)(() => System.OperatingSystem.IsLinux());
        _sessionType = sessionType ?? (Func<string?>)(() => System.Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"));
        _macAccessibilityTrusted = macAccessibilityTrusted ?? (Func<bool>)(() => true);
    }

    /// <summary>Raised when a registered shortcut fires (driver pump or simulation).</summary>
    public event Action<string, string>? Triggered;

    public void SimulateTrigger(string id, string phase)
    {
        Triggered?.Invoke(id, phase);
    }

    public IDisposable Attach(IEventContext context, string contextKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _registry.AddContext(contextKey);
        var registrations = new List<IDisposable>
        {
            context.RegisterInvokeHandler(
                KirieShortcutEvents.Register,
                (KirieShortcutBinding binding, CancellationToken _) =>
                    Task.FromResult(Register(contextKey, binding))),
            context.RegisterInvokeHandler(
                KirieShortcutEvents.Unregister,
                (KirieShortcutUnregisterPayload payload, CancellationToken _) =>
                {
                    if (!string.IsNullOrEmpty(payload?.Id))
                    {
                        UnregisterById(payload.Id);
                    }

                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                KirieShortcutEvents.UnregisterAll,
                (EmptyPayload _, CancellationToken _) =>
                {
                    UnregisterAllRenderer();
                    return Task.FromResult(new EmptyPayload());
                }),
            context.RegisterInvokeHandler(
                KirieShortcutEvents.List,
                (EmptyPayload _, CancellationToken _) => Task.FromResult(_registry.List().ToArray())),
        };
        return new KirieShortcutAttachment(this, contextKey, registrations);
    }

    /// <summary>Registers a main-owned shortcut that stays live without a renderer context.</summary>
    public KirieShortcutRegistrationResult RegisterMain(KirieShortcutBinding binding)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var refusal = KirieGlobalShortcutPolicy.RefusalReason(
            binding,
            keyUpDriverAvailable: false,
            _isLinux(),
            _sessionType(),
            _isMacOS(),
            _macAccessibilityTrusted());
        if (refusal is not null)
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, refusal);
        }

        if (_driver is null)
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Unsupported);
        }

        var result = _registry.RegisterMain(binding, _isMacOS());
        if (result.Ok)
        {
            _ = _driver.TryRegister(binding);
        }

        return result;
    }

    public void ReleaseWindow(string contextKey)
    {
        foreach (var binding in _registry.List())
        {
            if (_registry.TryGet(binding.Id, out var entry)
                && entry?.Owner == contextKey)
            {
                _driver?.Unregister(binding.Id);
            }
        }

        _registry.ReleaseOwner(contextKey);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _registry.UnregisterAll(includeMainOwned: true);
        _hookBindings.Clear();
        _driver?.Dispose();
    }

    private KirieShortcutRegistrationResult Register(string contextKey, KirieShortcutBinding binding)
    {
        if (string.IsNullOrWhiteSpace(binding?.Id))
        {
            throw new ArgumentException("Shortcut registration needs a binding id.", nameof(binding));
        }

        var refusal = KirieGlobalShortcutPolicy.RefusalReason(
            binding,
            keyUpDriverAvailable: false,
            _isLinux(),
            _sessionType(),
            _isMacOS(),
            _macAccessibilityTrusted());
        if (refusal is not null)
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, refusal);
        }

        if (!_registry.HasContext(contextKey))
        {
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Invalid);
        }

        var result = _registry.Register(contextKey, binding, _isMacOS());
        if (!result.Ok)
        {
            return result;
        }

        if (_driver is null)
        {
            _registry.Unregister(binding.Id);
            return new KirieShortcutRegistrationResult(binding.Id, false, KirieShortcutFailureReasons.Unsupported);
        }

        // The closed-window path in ReleaseWindow unregisters by id: when the
        // key-up driver lands, its unregister must run here too.
        var driverResult = _driver.TryRegister(binding);
        if (driverResult is { Ok: false })
        {
            _registry.Unregister(binding.Id);
            return driverResult;
        }

        if (binding.ReceiveKeyUps)
        {
            _hookBindings.Add(binding.Id);
        }

        return result;
    }

    private void UnregisterById(string id)
    {
        _driver?.Unregister(id);
        _hookBindings.Remove(id);
        _registry.Unregister(id);
    }

    private void UnregisterAllRenderer()
    {
        foreach (var binding in _registry.List())
        {
            if (_registry.TryGet(binding.Id, out var entry)
                && entry?.Owner != KirieGlobalShortcutRegistry.MainOwner)
            {
                _driver?.Unregister(binding.Id);
            }

            _hookBindings.Remove(binding.Id);
        }

        _registry.UnregisterAll();
    }

    private sealed class KirieShortcutAttachment(
        KirieGlobalShortcutService service,
        string contextKey,
        List<IDisposable> registrations) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var registration in registrations)
            {
                registration.Dispose();
            }

            service.ReleaseWindow(contextKey);
        }
    }
}
