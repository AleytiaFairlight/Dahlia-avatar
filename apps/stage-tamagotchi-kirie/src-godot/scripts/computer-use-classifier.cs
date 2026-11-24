/// <summary>
/// Permission category for one AUV CLI invocation: safe observation,
/// desktop state change, or rejected. Port of Electron's
/// <c>src/main/services/airi/computer-use/classifier.ts</c>
/// (<c>AuvCommandCategory</c>). Fail-closed: anything unrecognized,
/// unadmitted, or malformed is <see cref="Unknown"/>.
/// </summary>
internal enum AuvCommandCategory
{
    ReadOnly,
    Mutating,
    Unknown,
}

/// <summary>
/// The classification of one AUV invocation. Mirrors
/// <c>AuvCommandClassification</c>: the normalized command name, whether the
/// call only asks for help, and a human-readable reason.
/// </summary>
internal sealed record AuvCommandClassification(
    AuvCommandCategory Category,
    string? Command,
    bool IsHelp,
    string Reason);

/// <summary>
/// Pure classifier for AUV CLI commands admitted by the host. No state,
/// no side effects, no external dependencies. Port of
/// <c>classifyAuvCommand</c> plus the <c>READ_ONLY_COMMANDS</c>,
/// <c>MUTATING_COMMANDS</c>, <c>UNADMITTED_COMMANDS</c>, and
/// <c>MANAGED_FLAGS</c> sets.
/// </summary>
internal static class ComputerUseClassifier
{
    /// <summary>
    /// Commands that strictly read, capture, or observe desktop state.
    /// </summary>
    public static readonly HashSet<string> ReadOnlyCommands = new(StringComparer.Ordinal)
    {
        "display.capture",
        "display.captureRegion",
        "display.findText",
        "display.list",
        "display.waitForText",
        "window.list",
        "window.capture",
        "window.findText",
        "window.waitForText",
        "input.pointerPosition",
        "permission.probe",
        "media.getNowPlaying",
    };

    /// <summary>
    /// Commands that inject input, alter window state, or control media.
    /// Require explicit approval through <c>ComputerUsePendingActionManager</c>.
    /// </summary>
    public static readonly HashSet<string> MutatingCommands = new(StringComparer.Ordinal)
    {
        "screen.clickText",
        "window.clickText",
        "input.focusText",
        "input.axFocusText",
        "input.typeText",
        "input.pasteText",
        "input.key",
        "input.keys",
        "input.pressKeys",
        "input.holdKeys",
        "input.keyboard",
        "input.moveMouse",
        "input.scrollPoint",
        "input.clickPoint",
        "input.drag",
        "input.scroll",
        "input.scrollUntil",
        "app.activate",
        "mediaControl.play",
        "mediaControl.pause",
        "mediaControl.togglePlayPause",
        "mediaControl.next",
        "mediaControl.previous",
    };

    /// <summary>
    /// Commands that exist in the AUV CLI but are not admitted by the host.
    /// Explicitly cataloged so the admission boundary cannot drift.
    /// </summary>
    public static readonly HashSet<string> UnadmittedCommands = new(StringComparer.Ordinal)
    {
        "scan.frame",
        "scan.coverage",
        "overlay.outline",
        "overlay.cursor",
        "overlay.status",
        "overlay.captureFrame",
        "overlay.clickTarget",
    };

    /// <summary>
    /// Flags managed exclusively by the host runtime. Any caller attempt to
    /// pass them is rejected to prevent route/store bypasses.
    /// </summary>
    public static readonly string[] ManagedFlags =
    [
        "--credential-stdin",
        "--store-root",
        "--endpoint",
        "--device",
        "--device-id",
        "--run",
        "--config",
        "--profile",
        "--discovery-file",
        "--pairing-store",
    ];

    public static bool IsManagedFlag(string arg)
    {
        foreach (var flag in ManagedFlags)
        {
            if (arg == flag || arg.StartsWith(flag + "=", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Classifies one AUV CLI invocation. A null or malformed argv, a wrong
    /// root, an unadmitted command, or a host-managed flag all classify as
    /// <see cref="AuvCommandCategory.Unknown"/>.
    /// </summary>
    public static AuvCommandClassification Classify(IReadOnlyList<string>? argv)
    {
        if (argv is null || argv.Count == 0)
        {
            return new AuvCommandClassification(AuvCommandCategory.Unknown, null, false, "argv must be a non-empty array of strings");
        }

        for (var i = 0; i < argv.Count; i++)
        {
            var item = argv[i];
            if (string.IsNullOrEmpty(item) || item.Contains('\0'))
            {
                return new AuvCommandClassification(AuvCommandCategory.Unknown, null, false, $"argv item at index {i} is invalid (must be a non-empty string without null bytes)");
            }
        }

        var root = argv[0];
        if (root == "--help" || root == "-h" || root == "help")
        {
            return new AuvCommandClassification(AuvCommandCategory.ReadOnly, null, true, "Root help invocation");
        }

        if (root != "invoke")
        {
            return new AuvCommandClassification(AuvCommandCategory.Unknown, null, false, $"Expected 'invoke' as first argument, received '{root}'");
        }

        if (argv.Count == 1)
        {
            return new AuvCommandClassification(AuvCommandCategory.ReadOnly, null, true, "Bare invoke invocation prints usage information");
        }

        var sub = argv[1];
        if (sub == "--help" || sub == "-h" || sub == "help")
        {
            if (sub == "help" && argv.Count > 2)
            {
                var target = argv[2];
                if (ReadOnlyCommands.Contains(target) || MutatingCommands.Contains(target))
                {
                    return new AuvCommandClassification(AuvCommandCategory.ReadOnly, target, true, $"Help invocation for command '{target}'");
                }

                if (UnadmittedCommands.Contains(target))
                {
                    return new AuvCommandClassification(AuvCommandCategory.Unknown, target, true, $"Command '{target}' is not admitted or supported by Dahlia host");
                }

                return new AuvCommandClassification(AuvCommandCategory.Unknown, target, true, $"Unknown command '{target}' for help query");
            }

            return new AuvCommandClassification(AuvCommandCategory.ReadOnly, null, true, "Invoke help invocation");
        }

        if (UnadmittedCommands.Contains(sub))
        {
            return new AuvCommandClassification(
                AuvCommandCategory.Unknown,
                sub,
                HasHelpFlag(argv, 2),
                $"AUV command '{sub}' is not admitted or supported by Dahlia host");
        }

        var isReadOnly = ReadOnlyCommands.Contains(sub);
        var isMutating = MutatingCommands.Contains(sub);
        if (!isReadOnly && !isMutating)
        {
            return new AuvCommandClassification(
                AuvCommandCategory.Unknown,
                sub,
                HasHelpFlag(argv, 2),
                $"Unrecognized AUV command '{sub}'");
        }

        for (var i = 2; i < argv.Count; i++)
        {
            if (IsManagedFlag(argv[i]))
            {
                return new AuvCommandClassification(AuvCommandCategory.Unknown, sub, false, $"Command contains forbidden host-managed flag '{argv[i]}'");
            }
        }

        if (HasHelpFlag(argv, 2))
        {
            return new AuvCommandClassification(AuvCommandCategory.ReadOnly, sub, true, $"Help documentation request for '{sub}'");
        }

        if (isReadOnly)
        {
            return new AuvCommandClassification(AuvCommandCategory.ReadOnly, sub, false, $"Read-only desktop observation command '{sub}'");
        }

        return new AuvCommandClassification(AuvCommandCategory.Mutating, sub, false, $"Mutating desktop command '{sub}'");
    }

    /// <summary>
    /// Whether an argument token is an exact help flag before any positional
    /// delimiter (<c>--</c>). Anything after <c>--</c> is positional.
    /// </summary>
    private static bool HasHelpFlag(IReadOnlyList<string> argv, int start)
    {
        for (var i = start; i < argv.Count; i++)
        {
            var arg = argv[i];
            if (arg == "--")
            {
                break;
            }

            if (arg == "--help" || arg == "-h")
            {
                return true;
            }
        }

        return false;
    }
}
