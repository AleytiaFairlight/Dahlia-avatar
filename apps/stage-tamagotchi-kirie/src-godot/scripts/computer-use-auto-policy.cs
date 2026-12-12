using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// One prepared local shell operation under review. Carries the fields the
/// policy cage reads; extra host fields are ignored. Mirrors the
/// <c>TerminalSnapshot</c> shape from
/// <c>@proj-airi/stage-shared/terminal-approval</c> as used by
/// <c>computer-use/auto-policy.ts</c> and
/// <c>action-manager.ts</c> (<c>createTerminalAction</c>).
/// </summary>
internal sealed record ComputerUseTerminalSnapshot(
    string RequestId,
    string ToolCallId,
    string Shell,
    IReadOnlyList<string> Argv,
    string Command,
    string? RequestedCwd,
    string EffectiveCwd,
    double? TimeoutMs,
    string ExecutorPlatform,
    string Protocol = "airi-terminal-approval/1",
    string PreparedId = "",
    string CwdSource = "runner-state",
    long ExecutorPid = 0,
    string ExecutorCwd = "",
    bool Detached = false,
    bool WindowsHide = false)
{
    /// <summary>Canonical identity of the immutable operation, for duplicate detection.</summary>
    public string CanonicalKey()
    {
        var argv = string.Join("\0", Argv);
        return string.Join("\0", RequestId, ToolCallId, Shell, argv, Command, RequestedCwd ?? string.Empty, EffectiveCwd, TimeoutMs?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, ExecutorPlatform);
    }
}

/// <summary>The scope that an Auto (or Full) grant keeps. Mirrors <c>AutoScope</c>.</summary>
internal sealed record ComputerUseAutoScope(string? WorkspaceRoot, string? FrozenAppName);

/// <summary>
/// One Auto review card. The terminal shape carries the workspace-relative
/// directory, command, and review class; the desktop shape carries the
/// frozen app scope, target, and grounding. Mirrors
/// <c>AutoApprovalCard</c> (the <c>terminal</c> and <c>computer_use</c>
/// variants).
/// </summary>
internal abstract record ComputerUseAutoCard(string Lane);

/// <summary>Review card for one frozen shell command.</summary>
internal sealed record ComputerUseTerminalAutoCard(string Cwd, string Command, string ReviewClass)
    : ComputerUseAutoCard("terminal");

/// <summary>Review card for one frozen desktop action.</summary>
internal sealed record ComputerUseComputerAutoCard(
    string ActionKind,
    string AppName,
    string WindowTitle,
    string TargetName,
    string TargetCandidateId,
    string GroundingSnapshotId,
    string Detail)
    : ComputerUseAutoCard("computer_use")
{
    public string ReviewClass => "desktop";
}

/// <summary>
/// The cage verdict for one frozen operation. Mirrors
/// <c>AutoDecision</c>: <c>Allow</c> runs without review, <c>Refuse</c>
/// never runs, <c>Review</c> needs one model review of <see cref="Card"/>.
/// </summary>
internal sealed record ComputerUseAutoDecision(string Outcome, string Reason, ComputerUseAutoCard? Card)
{
    public static ComputerUseAutoDecision Allow(string reason) => new("allow", reason, null);
    public static ComputerUseAutoDecision Refuse(string reason) => new("refuse", reason, null);
    public static ComputerUseAutoDecision Review(string reason, ComputerUseAutoCard card) => new("review", reason, card);
}

/// <summary>
/// One frozen desktop action under Computer Use Auto review. The live
/// action input travels as a plain dictionary; only the fields the cage
/// reads are inspected. Mirrors <c>ComputerUseAutoInput</c>.
/// </summary>
internal sealed record ComputerUseAutoInput(
    string FrozenAppName,
    string ActionKind,
    string? AppName,
    string? WindowTitle,
    bool ContextAvailable,
    string? TargetLabel,
    string? GroundingSnapshotId,
    IReadOnlyDictionary<string, object?>? ActionInput);

/// <summary>What the host can see of the foreground window right now.</summary>
internal sealed record ComputerUseForegroundContext(bool Available, string? AppName, string? WindowTitle);

/// <summary>One live grounding snapshot for a desktop click target.</summary>
internal sealed record ComputerUseGroundingSnapshot(string SnapshotId, IReadOnlyList<(string Id, string? Label)> TargetCandidates);

/// <summary>
/// The policy cage: pure allow/refuse/review decisions for Command Auto
/// and Computer Use Auto. The cage refuses anything it cannot prove, and
/// never asks the model to widen that result.
///
/// Port of Electron's
/// <c>src/main/services/airi/computer-use/auto-policy.ts</c>.
///
/// Kirie differences:
/// - Path resolution uses best-effort canonicalization
///   (<c>File.ResolveLinkTarget</c> with a nearest-existing-ancestor
///   fallback) instead of <c>fs.realpathSync.native</c>; behavior matches
///   for non-symlink paths.
/// - Card byte size is measured over a deterministic minimal JSON encoding
///   with the same field order as <c>JSON.stringify</c> on the TS card, so
///   the 2048-byte cap trips on the same cards.
/// </summary>
internal static class ComputerUseAutoPolicy
{
    /// <summary>A review card above this size is refused instead of being truncated or sent.</summary>
    public const int AutoReviewCardMaxBytes = 2048;

    private static readonly HashSet<string> ReadOnlyList = new(StringComparer.OrdinalIgnoreCase) { "pwd", "ls", "get-location", "get-childitem" };
    private static readonly HashSet<string> ReadOnlyGit = new(StringComparer.OrdinalIgnoreCase) { "log" };
    private static readonly HashSet<string> DeleteCommands = new(StringComparer.OrdinalIgnoreCase) { "rm", "del", "remove-item" };
    private static readonly HashSet<string> WriteCommands = new(StringComparer.OrdinalIgnoreCase) { "mkdir", "mv", "cp", "move-item", "copy-item", "set-content", "out-file", "new-item" };
    private static readonly HashSet<string> RefuseCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "python3", "node", "npm", "npx", "pnpm", "yarn", "cmd", "bash", "sh", "zsh",
        "curl", "wget", "ssh", "scp", "ftp", "invoke-expression", "iex",
    };
    private static readonly HashSet<string> PrivilegeCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "sudo", "su", "doas", "runas", "gsudo", "shutdown", "reboot", "halt", "poweroff",
        "format", "mkfs", "diskpart", "dd",
    };
    private static readonly HashSet<string> SecretNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".aws", ".gnupg", ".netrc", "id_rsa", "id_ed25519",
        "credentials", "credentials.json", "secrets", "keychain",
    };
    private static readonly HashSet<string> DesktopAllow = new(StringComparer.Ordinal) { "wait" };
    private static readonly HashSet<string> DesktopReview = new(StringComparer.Ordinal)
    {
        "desktop_click_target", "type_text", "press_keys", "open_app", "focus_app",
        "browser_dom_click", "browser_dom_set_input_value", "browser_dom_check_checkbox",
        "browser_dom_select_option", "browser_dom_trigger_event",
    };
    private static readonly Dictionary<string, string[]> BrowserMutationFields = new(StringComparer.Ordinal)
    {
        ["browser_dom_set_input_value"] = ["value", "simulateKeystrokes", "blur"],
        ["browser_dom_select_option"] = ["value", "option", "label"],
        ["browser_dom_check_checkbox"] = ["checked"],
        ["browser_dom_trigger_event"] = ["eventName", "eventType", "opts", "event"],
    };
    private static readonly Regex[] WindowDeny =
    [
        new("password", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("passcode", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("keychain", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("1password", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("bitwarden", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("authenticator", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("wallet", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("seed phrase", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("keepass", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("lastpass", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("dashlane", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new("密码", RegexOptions.Compiled),
        new("口令", RegexOptions.Compiled),
        new("钱包", RegexOptions.Compiled),
        new("剪贴板", RegexOptions.Compiled),
        new("密钥", RegexOptions.Compiled),
    ];
    private static readonly Regex[] TerminalWindow =
    [
        new(@"\bterminal\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bconsole\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bcommand prompt\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bpowershell\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(?:cmd|pwsh)(?:\.exe)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\biterm2?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bwezterm\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\balacritty\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bkitty\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    ];

    // -- Grants ------------------------------------------------------------

    /// <summary>A denied foreground application blocks Computer Use Auto grant.</summary>
    public static bool IsAutoGrantForegroundDenied(string? appName, string? windowTitle)
    {
        return IsDeniedWindow(appName) || IsDeniedWindow(windowTitle) || IsTerminalWindow(appName) || IsTerminalWindow(windowTitle);
    }

    /// <summary>
    /// Reads the scope one Auto mode keeps: the workspace of Command Auto, or the
    /// app of Computer Use Auto. Full keeps none. Mirrors <c>readAutoScope</c> /
    /// <c>AutoScope</c> in <c>computer-use/auto-policy.ts</c>.
    /// </summary>
    public static async Task<(ComputerUseAutoScope? Scope, string? UnavailableReason)> ReadAutoScopeAsync(
        ComputerUseLane lane,
        ComputerUseApprovalMode mode,
        Func<Task<string?>>? readCommandWorkspace,
        Func<Task<ComputerUseForegroundApp?>>? readForegroundApp)
    {
        if (mode == ComputerUseApprovalMode.Full)
        {
            return (new ComputerUseAutoScope(null, null), null);
        }

        if (lane == ComputerUseLane.Terminal)
        {
            var workspaceRoot = readCommandWorkspace is not null ? await readCommandWorkspace().ConfigureAwait(false) : null;
            return string.IsNullOrEmpty(workspaceRoot)
                ? (null, "workspace_unavailable")
                : (new ComputerUseAutoScope(workspaceRoot, null), null);
        }

        var foreground = readForegroundApp is not null ? await readForegroundApp().ConfigureAwait(false) : null;
        var appName = (foreground?.AppName ?? string.Empty).Trim();
        if (appName.Length == 0)
        {
            return (null, "foreground_unavailable");
        }

        // Auto never acts in a password manager, an authenticator, a wallet, or a terminal.
        if (IsAutoGrantForegroundDenied(foreground!.AppName, foreground.WindowTitle))
        {
            return (null, "foreground_denied");
        }

        return (new ComputerUseAutoScope(null, appName), null);
    }

    /// <summary>
    /// Compares one frozen application name with the current name. The match
    /// is exact after trimming, ignoring case.
    /// </summary>
    public static bool AppsMatchForAuto(string frozenAppName, string? currentAppName)
    {
        var frozen = frozenAppName.Trim().ToLowerInvariant();
        var current = (currentAppName ?? string.Empty).Trim().ToLowerInvariant();
        return frozen.Length > 0 && frozen == current;
    }

    /// <summary>Rejects dispatch when the foreground window no longer matches a review card.</summary>
    public static bool ForegroundMatchesComputerCard(ComputerUseComputerAutoCard card, ComputerUseForegroundContext context)
    {
        if (!context.Available)
        {
            return false;
        }

        if (!AppsMatchForAuto(card.AppName, context.AppName))
        {
            return false;
        }

        return (context.WindowTitle ?? string.Empty).Trim() == card.WindowTitle;
    }

    /// <summary>Rejects dispatch when the live grounding snapshot no longer matches a desktop click review card.</summary>
    public static bool GroundingMatchesComputerCard(ComputerUseComputerAutoCard card, ComputerUseGroundingSnapshot? snapshot)
    {
        if (card.ActionKind != "desktop_click_target")
        {
            return true;
        }

        if (snapshot is null || card.GroundingSnapshotId.Trim().Length == 0 || card.TargetCandidateId.Trim().Length == 0)
        {
            return false;
        }

        if (snapshot.SnapshotId != card.GroundingSnapshotId)
        {
            return false;
        }

        foreach (var (id, label) in snapshot.TargetCandidates)
        {
            if (id == card.TargetCandidateId)
            {
                return (label ?? string.Empty).Trim() == card.TargetName.Trim();
            }
        }

        return false;
    }

    // -- Command Auto -------------------------------------------------------

    /// <summary>
    /// Decides whether one frozen shell command may run under Command Auto.
    /// </summary>
    public static ComputerUseAutoDecision DecideCommandAuto(ComputerUseTerminalSnapshot snapshot, string workspaceRoot)
    {
        var tokens = ParseSimpleCommand(snapshot.Command, snapshot.ExecutorPlatform);
        if (tokens is null)
        {
            return ComputerUseAutoDecision.Refuse("The command could not be checked safely.");
        }

        if (MentionsSecret(tokens) || IsPrivilegeCommand(tokens))
        {
            return ComputerUseAutoDecision.Refuse("The command reaches secrets or a privileged operation.");
        }

        if (tokens.Any(token => token.IndexOfAny(new[] { '*', '?', '[' }) >= 0))
        {
            return ComputerUseAutoDecision.Refuse("The command uses a shell pattern that Auto cannot check.");
        }

        var platform = snapshot.ExecutorPlatform;
        var workspace = ResolveExistingPath(workspaceRoot, platform);
        var effectiveCwd = ResolveExistingPath(snapshot.EffectiveCwd, platform);
        if (!IsInsideRoot(workspace, effectiveCwd, platform))
        {
            return ComputerUseAutoDecision.Refuse("The command directory is outside the Auto workspace.");
        }

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var checkBareExisting = index > 0 && !token.StartsWith("-", StringComparison.Ordinal);
            var resolved = ResolvePathToken(token, effectiveCwd, platform, checkBareExisting);
            if (resolved.Unsafe || (resolved is { Skip: false } && !IsInsideRoot(workspace, resolved.Path!, platform)))
            {
                return ComputerUseAutoDecision.Refuse("The command reaches a path outside the Auto workspace.");
            }
        }

        if (IsReadOnlyCommand(tokens))
        {
            return ComputerUseAutoDecision.Allow("The command is read-only inside the Auto workspace.");
        }

        if (IsBroadDelete(tokens, workspace, effectiveCwd, platform))
        {
            return ComputerUseAutoDecision.Refuse("The command removes too much of the Auto workspace.");
        }

        var reviewClass = CommandReviewClass(tokens);
        if (reviewClass is null)
        {
            return ComputerUseAutoDecision.Refuse("Command Auto does not allow this command.");
        }

        var card = new ComputerUseTerminalAutoCard(RelativeCwd(workspace, effectiveCwd, platform), snapshot.Command, reviewClass);
        if (CardBytes(card) > AutoReviewCardMaxBytes)
        {
            return ComputerUseAutoDecision.Refuse("The action card is too long to review.");
        }

        return ComputerUseAutoDecision.Review("The command changes the Auto workspace.", card);
    }

    /// <summary>
    /// Decides whether one frozen desktop action may run under Computer Use
    /// Auto. The frozen application name is the positive scope. Unnamed
    /// clicks are refused.
    /// </summary>
    public static ComputerUseAutoDecision DecideComputerUseAuto(ComputerUseAutoInput input)
    {
        if (!input.ContextAvailable)
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto cannot see the foreground window.");
        }

        if (!AppsMatchForAuto(input.FrozenAppName, input.AppName))
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses applications outside the frozen scope.");
        }

        if (IsDeniedWindow(input.AppName) || IsDeniedWindow(input.WindowTitle))
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses this application.");
        }

        if (IsTerminalWindow(input.AppName) || IsTerminalWindow(input.WindowTitle))
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses terminal windows. Use Command approval for shell commands.");
        }

        var fields = input.ActionInput;
        if (input.ActionKind == "type_text" && fields is not null
            && fields.TryGetValue("pressEnter", out var pressEnter) && pressEnter is true)
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses submitted text.");
        }

        if (input.ActionKind is "clipboard_read_text" or "clipboard_write_text" or "secret_read_env_value"
            || input.ActionKind.StartsWith("pty_", StringComparison.Ordinal))
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses clipboard, secrets, and new terminals.");
        }

        if (input.ActionKind == "click")
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses coordinate clicks without a target name.");
        }

        if (HasScreenPoint(input) && input.ActionKind is "scroll" or "type_text")
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses actions aimed at a screen coordinate.");
        }

        if (input.ActionKind == "scroll")
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto cannot pin scrolling to the frozen application.");
        }

        if (DesktopAllow.Contains(input.ActionKind))
        {
            return ComputerUseAutoDecision.Allow("The desktop action does not change input.");
        }

        if (!DesktopReview.Contains(input.ActionKind))
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto does not recognize this action.");
        }

        if ((input.ActionKind is "open_app" or "focus_app") && !TargetsFrozenApp(input))
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses opening or focusing another application.");
        }

        var targetName = DesktopTargetName(input);
        if (targetName.Length == 0)
        {
            return ComputerUseAutoDecision.Refuse("Computer Use Auto refuses actions without a target name.");
        }

        var targetCandidateId = input.ActionKind == "desktop_click_target"
            && fields is not null
            && fields.TryGetValue("candidateId", out var candidate) && candidate is string candidateText
            ? candidateText
            : string.Empty;
        var card = new ComputerUseComputerAutoCard(
            input.ActionKind,
            input.AppName ?? string.Empty,
            (input.WindowTitle ?? string.Empty).Trim(),
            targetName,
            targetCandidateId,
            input.ActionKind == "desktop_click_target" ? input.GroundingSnapshotId ?? string.Empty : string.Empty,
            DesktopDetail(input));
        if (CardBytes(card) > AutoReviewCardMaxBytes)
        {
            return ComputerUseAutoDecision.Refuse("The action card is too long to review.");
        }

        return ComputerUseAutoDecision.Review("The desktop action needs review.", card);
    }

    /// <summary>
    /// Ask may commit a narrow read-only command without a dialog. Path
    /// arguments still wait, because Ask has no workspace cage.
    /// </summary>
    public static bool IsAskReadOnlyCommand(ComputerUseTerminalSnapshot snapshot)
    {
        var tokens = ParseSimpleCommand(snapshot.Command, snapshot.ExecutorPlatform);
        if (tokens is null || MentionsSecret(tokens) || IsPrivilegeCommand(tokens))
        {
            return false;
        }

        var name = CommandName(tokens[0]);
        var flagsOnly = tokens.Skip(name == "git" ? 2 : 1).All(token => token.StartsWith("-", StringComparison.Ordinal) && !token.Contains('='));
        if (name is "pwd" or "get-location" or "ls" or "get-childitem")
        {
            return flagsOnly;
        }

        if (name == "git")
        {
            var subcommand = tokens.Count > 1 ? tokens[1].ToLowerInvariant() : null;
            return subcommand is not null && ReadOnlyGit.Contains(subcommand) && flagsOnly && GitReadOnlyArgs(tokens);
        }

        return false;
    }

    /// <summary>Byte size of one card under the deterministic minimal JSON encoding.</summary>
    public static int CardBytes(ComputerUseAutoCard card)
    {
        return Encoding.UTF8.GetByteCount(CardJson(card));
    }

    internal static string CardJson(ComputerUseAutoCard card)
    {
        if (card is ComputerUseTerminalAutoCard terminal)
        {
            return "{\"lane\":\"terminal\",\"cwd\":" + JsonQuote(terminal.Cwd)
                + ",\"command\":" + JsonQuote(terminal.Command)
                + ",\"reviewClass\":" + JsonQuote(terminal.ReviewClass) + "}";
        }

        var computer = (ComputerUseComputerAutoCard)card;
        return "{\"lane\":\"computer_use\",\"actionKind\":" + JsonQuote(computer.ActionKind)
            + ",\"appName\":" + JsonQuote(computer.AppName)
            + ",\"windowTitle\":" + JsonQuote(computer.WindowTitle)
            + ",\"reviewClass\":\"desktop\",\"targetName\":" + JsonQuote(computer.TargetName)
            + ",\"targetCandidateId\":" + JsonQuote(computer.TargetCandidateId)
            + ",\"groundingSnapshotId\":" + JsonQuote(computer.GroundingSnapshotId)
            + ",\"detail\":" + JsonQuote(computer.Detail) + "}";
    }

    private static string JsonQuote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (ch < 0x20)
                    {
                        builder.Append("\\u");
                        builder.Append(((int)ch).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    // -- Command helpers ---------------------------------------------------

    private static string? CommandReviewClass(List<string> tokens)
    {
        var name = CommandName(tokens[0]);
        if (RefuseCommands.Contains(name))
        {
            return null;
        }

        if (DeleteCommands.Contains(name))
        {
            return "delete";
        }

        if (WriteCommands.Contains(name))
        {
            return "write";
        }

        if (name != "git")
        {
            return null;
        }

        var subcommand = tokens.Count > 1 ? tokens[1].ToLowerInvariant() : null;
        if (subcommand is null)
        {
            return null;
        }

        return subcommand is "rm" or "mv" ? "delete" : null;
    }

    private static bool IsBroadDelete(List<string> tokens, string workspaceRoot, string cwd, string platform)
    {
        var name = CommandName(tokens[0]);
        var recursive = tokens.Any(IsRecursiveDeleteFlag);
        if (!recursive)
        {
            return false;
        }

        if (!DeleteCommands.Contains(name) && (name != "git" || tokens.Count < 2 || tokens[1].ToLowerInvariant() != "rm"))
        {
            return false;
        }

        var targets = tokens.Where(token => !token.StartsWith("-", StringComparison.Ordinal)).ToList();
        var rootToken = targets.Find((token) =>
        {
            var resolved = ResolvePathToken(token, cwd, platform);
            if (resolved.Skip || resolved.Unsafe)
            {
                return token is "." or "*" || token == workspaceRoot;
            }

            return !IsInsideRoot(workspaceRoot, resolved.Path!, platform)
                || NormalizeForCompare(resolved.Path!, platform) == NormalizeForCompare(FullResolve(workspaceRoot, platform), platform);
        });
        return targets.Any(token => token is "." or "*") || rootToken is not null;
    }

    internal static List<string>? ParseSimpleCommand(string command, string platform)
    {
        if (platform != "win32" && command.Contains('\\'))
        {
            return null;
        }

        if (Regex.IsMatch(command, @"\bInvoke-Expression\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(command, @"\biex\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(command, "-EncodedCommand", RegexOptions.IgnoreCase)
            || Regex.IsMatch(command, @"\bcmd(?:\.exe)?\s+/c\b", RegexOptions.IgnoreCase))
        {
            return null;
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        foreach (var ch in command)
        {
            if (quote == '\'')
            {
                if (ch == '\'')
                {
                    quote = null;
                }
                else
                {
                    current.Append(ch);
                }

                continue;
            }

            if (quote == '"')
            {
                if (ch == '"')
                {
                    quote = null;
                    continue;
                }

                if (ch is '$' or '`' or '\\' or '!')
                {
                    return null;
                }

                current.Append(ch);
                continue;
            }

            if (ch is '\'' or '"')
            {
                quote = ch;
                continue;
            }

            if (ch is ' ' or '\t')
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            if ("\n\r;&|<>`$(){}".Contains(ch))
            {
                return null;
            }

            current.Append(ch);
        }

        if (quote.HasValue)
        {
            return null;
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens.Count > 0 ? tokens : null;
    }

    private static bool IsReadOnlyCommand(List<string> tokens)
    {
        var name = CommandName(tokens[0]);
        if (ReadOnlyList.Contains(name))
        {
            return true;
        }

        if (name != "git")
        {
            return false;
        }

        var subcommand = tokens.Count > 1 ? tokens[1].ToLowerInvariant() : null;
        return subcommand is not null && ReadOnlyGit.Contains(subcommand) && GitReadOnlyArgs(tokens);
    }

    private static bool GitReadOnlyArgs(List<string> tokens)
    {
        foreach (var token in tokens.Skip(2))
        {
            if (!token.StartsWith("-", StringComparison.Ordinal))
            {
                return false;
            }

            if (token.Contains('=') || token == "-c" || token.StartsWith("--output", StringComparison.Ordinal)
                || token.StartsWith("--textconv", StringComparison.Ordinal) || token.StartsWith("--ext-diff", StringComparison.Ordinal))
            {
                return false;
            }

            if (IsGitPatchFlag(token))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsGitPatchFlag(string token)
    {
        if (token is "-p" or "-u" or "--patch" or "--unified")
        {
            return true;
        }

        if (!token.StartsWith("-", StringComparison.Ordinal) || token.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        var body = token[1..].ToLowerInvariant();
        return body.Contains('p') || body.Contains('u');
    }

    private static bool IsPrivilegeCommand(List<string> tokens) => PrivilegeCommands.Contains(CommandName(tokens[0]));

    private static bool MentionsSecret(IReadOnlyList<string> tokens)
    {
        foreach (var token in tokens)
        {
            foreach (var part in token.Split([' ', '\t', '\\', '/'], StringSplitOptions.None))
            {
                var name = part.Trim().ToLowerInvariant().Trim('\'', '"');
                if (SecretNames.Contains(name) || name.StartsWith(".env", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string CommandName(string token) => token.ToLowerInvariant();

    /// <summary>Reads a path glued to an option, for example <c>-t/tmp/out</c>.</summary>
    private static string? AttachedOptionPath(string token)
    {
        var body = token.StartsWith("--", StringComparison.Ordinal) ? token[2..] : token[1..];
        var match = Regex.Match(body, @"(?:[/\\]|\.\.|[a-z]:[/\\]).*$", RegexOptions.IgnoreCase);
        return match.Success ? match.Value : null;
    }

    private sealed record PathToken(bool Skip, bool Unsafe, string? Path)
    {
        public static PathToken Skipped() => new(true, false, null);
        public static PathToken Dangerous() => new(false, true, null);
        public static PathToken Resolved(string path) => new(false, false, path);
    }

    private static PathToken ResolvePathToken(string token, string cwd, string platform, bool checkBareExisting = false)
    {
        if (token == "--")
        {
            return PathToken.Skipped();
        }

        if (token.StartsWith("-", StringComparison.Ordinal))
        {
            var separator = token.IndexOf('=');
            if (separator != -1)
            {
                var value = token[(separator + 1)..];
                return value.Length > 0 ? ResolvePathToken(value, cwd, platform, checkBareExisting) : PathToken.Skipped();
            }

            var attached = AttachedOptionPath(token);
            if (attached is null)
            {
                return PathToken.Skipped();
            }

            return attached.Length > 0 ? ResolvePathToken(attached, cwd, platform, true) : PathToken.Dangerous();
        }

        if (token.StartsWith("~", StringComparison.Ordinal) || token.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return PathToken.Dangerous();
        }

        var looksLikePath = token.StartsWith("/") || token.StartsWith("\\") || token.StartsWith(".")
            || Regex.IsMatch(token, @"^[A-Z]:[\\/]", RegexOptions.IgnoreCase)
            || token.Contains('\\')
            || (token.Contains('/') && !token.Contains("://"));
        if (!looksLikePath)
        {
            return checkBareExisting ? ResolveBareExistingToken(token, cwd, platform) : PathToken.Skipped();
        }

        var resolved = IsAbsoluteFor(token, platform) ? Normalize(token, platform) : CombineResolve(cwd, token, platform);
        return PathToken.Resolved(CanonicalExistingAncestor(resolved, platform));
    }

    /// <summary>
    /// A missing path keeps its nearest existing ancestor. That ancestor is
    /// canonicalized, so a symlink cannot hide an escape behind its lexical path.
    /// </summary>
    private static string CanonicalExistingAncestor(string resolved, string platform)
    {
        var probe = resolved;
        while (true)
        {
            if (ExistsAsPath(probe))
            {
                return Canonicalize(probe);
            }

            var parent = ParentOf(probe, platform);
            if (parent == probe)
            {
                return resolved;
            }

            probe = parent;
        }
    }

    private static bool ExistsAsPath(string value)
    {
        try
        {
            return File.Exists(value) || Directory.Exists(value);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRecursiveDeleteFlag(string token)
    {
        if (Regex.IsMatch(token, @"^(?:--recursive|-recurse)$", RegexOptions.IgnoreCase))
        {
            return true;
        }

        return Regex.IsMatch(token, @"^-[a-z]+$", RegexOptions.IgnoreCase) && token.ToLowerInvariant().Contains('r');
    }

    // -- Desktop helpers ----------------------------------------------------

    private static bool HasScreenPoint(ComputerUseAutoInput input)
    {
        var fields = input.ActionInput;
        if (fields is null)
        {
            return false;
        }

        return (fields.TryGetValue("x", out var x) && IsNumber(x))
            || (fields.TryGetValue("y", out var y) && IsNumber(y));
    }

    private static bool IsNumber(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static bool TargetsFrozenApp(ComputerUseAutoInput input)
    {
        var app = input.ActionInput is not null
            && input.ActionInput.TryGetValue("app", out var raw) ? raw as string : null;
        return app is not null && AppsMatchForAuto(input.FrozenAppName, app);
    }

    private static string DesktopTargetName(ComputerUseAutoInput input)
    {
        var fields = input.ActionInput ?? new Dictionary<string, object?>();
        if (input.ActionKind == "desktop_click_target")
        {
            return (input.TargetLabel ?? string.Empty).Trim();
        }

        if (input.ActionKind == "type_text" && fields.TryGetValue("text", out var text) && text is string textValue)
        {
            return textValue;
        }

        if (input.ActionKind == "press_keys" && fields.TryGetValue("keys", out var keys) && keys is System.Collections.IEnumerable keysList)
        {
            var parts = new List<string>();
            foreach (var key in keysList)
            {
                if (key is string keyText)
                {
                    parts.Add(keyText);
                }
            }

            return string.Join("+", parts);
        }

        if ((input.ActionKind is "open_app" or "focus_app") && fields.TryGetValue("app", out var app) && app is string appValue)
        {
            return appValue;
        }

        if (input.ActionKind.StartsWith("browser_dom_", StringComparison.Ordinal)
            && fields.TryGetValue("selector", out var selector) && selector is string selectorValue)
        {
            return selectorValue;
        }

        return string.Empty;
    }

    private static string DesktopDetail(ComputerUseAutoInput input)
    {
        var fields = input.ActionInput ?? new Dictionary<string, object?>();
        if (input.ActionKind.StartsWith("browser_dom_", StringComparison.Ordinal))
        {
            var keys = new List<string> { "tabId", "frameIds" };
            if (BrowserMutationFields.TryGetValue(input.ActionKind, out var extra))
            {
                keys.AddRange(extra);
            }

            return MutationPayload(fields, keys);
        }

        if (input.ActionKind == "type_text" && fields.TryGetValue("text", out var text) && text is string)
        {
            return string.Empty;
        }

        if (input.ActionKind == "press_keys")
        {
            return string.Empty;
        }

        if (input.ActionKind == "desktop_click_target")
        {
            return (input.TargetLabel ?? string.Empty).Trim();
        }

        return string.Empty;
    }

    private static string MutationPayload(IReadOnlyDictionary<string, object?> fields, IReadOnlyList<string> keys)
    {
        var builder = new StringBuilder("{");
        var first = true;
        foreach (var key in keys)
        {
            if (!fields.TryGetValue(key, out var value) || value is null)
            {
                continue;
            }

            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            builder.Append(JsonQuote(key));
            builder.Append(':');
            builder.Append(JsonValue(value));
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static string JsonValue(object? value) => value switch
    {
        null => "null",
        string text => JsonQuote(text),
        bool flag => flag ? "true" : "false",
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal
            => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "null",
        System.Collections.IEnumerable list => JsonArray(list),
        _ => JsonQuote(value.ToString() ?? string.Empty),
    };

    private static string JsonArray(System.Collections.IEnumerable list)
    {
        var builder = new StringBuilder("[");
        var first = true;
        foreach (var item in list)
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            builder.Append(JsonValue(item));
        }

        builder.Append(']');
        return builder.ToString();
    }

    // -- Path helpers ---------------------------------------------------------

    private static bool IsWindowsPlatform(string platform) => platform == "win32";

    private static char Separator(string platform) => IsWindowsPlatform(platform) ? '\\' : '/';

    private static string Normalize(string value, string platform)
    {
        var win = IsWindowsPlatform(platform);
        var parts = value.Split(['/', '\\'], StringSplitOptions.None);
        var rooted = win
            ? Regex.IsMatch(value, @"^[A-Za-z]:([\\/]|$)") || value.StartsWith(@"\\") || value.StartsWith("\\")
            : value.StartsWith('/');
        return JoinNormalized(parts, rooted, win);
    }

    private static string CombineResolve(string cwd, string token, string platform)
    {
        var win = IsWindowsPlatform(platform);
        var combined = cwd.TrimEnd('/', '\\') + Separator(platform) + token;
        return Normalize(combined, platform);
    }

    private static string FullResolve(string value, string platform)
    {
        if (IsAbsoluteFor(value, platform))
        {
            return Normalize(value, platform);
        }

        return CombineResolve(CurrentDirectoryOf(platform), value, platform);
    }

    private static string CurrentDirectoryOf(string platform)
    {
        var cwd = Directory.GetCurrentDirectory();
        return IsWindowsPlatform(platform) ? cwd.Replace('/', '\\') : cwd.Replace('\\', '/');
    }

    private static string JoinNormalized(string[] parts, bool rooted, bool win)
    {
        var stack = new List<string>();
        string? prefix = null;
        var index = 0;
        if (win && parts.Length > 0 && Regex.IsMatch(parts[0], @"^[A-Za-z]:$"))
        {
            prefix = parts[0] + "\\";
            index = 1;
        }
        else if (win && rooted && parts.Length >= 2 && parts[0].Length == 0 && parts[1].Length == 0)
        {
            prefix = @"\\";
            index = 2;
        }

        for (; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part.Length == 0 || part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(part);
        }

        var sep = win ? "\\" : "/";
        if (prefix is not null)
        {
            return stack.Count == 0 ? prefix : prefix + string.Join("\\", stack);
        }

        return (rooted ? sep : string.Empty) + string.Join(sep, stack);
    }

    private static bool IsAbsoluteFor(string value, string platform)
    {
        if (IsWindowsPlatform(platform))
        {
            return Regex.IsMatch(value, @"^[A-Za-z]:[\\/]") || value.StartsWith(@"\\") || value.StartsWith("\\");
        }

        return value.StartsWith('/');
    }

    private static string ParentOf(string value, string platform)
    {
        var normalized = Normalize(value, platform);
        var sep = Separator(platform);
        var trimmed = normalized.TrimEnd(sep);
        if (trimmed.Length == 0 || (IsWindowsPlatform(platform) && Regex.IsMatch(trimmed, @"^[A-Za-z]:$")))
        {
            return normalized;
        }

        var slash = trimmed.LastIndexOf(sep);
        if (slash < 0)
        {
            return normalized;
        }

        if (slash == 0)
        {
            return Separator(platform).ToString();
        }

        return trimmed[..slash];
    }

    private static bool IsInsideRoot(string root, string target, string platform)
    {
        var win = IsWindowsPlatform(platform);
        var rootResolved = NormalizeForCompare(FullResolve(root, platform), platform);
        var targetResolved = NormalizeForCompare(FullResolve(target, platform), platform);
        if (targetResolved == rootResolved)
        {
            return true;
        }

        var sep = win ? "\\" : "/";
        if (!rootResolved.EndsWith(sep))
        {
            rootResolved += sep;
        }

        return targetResolved.StartsWith(rootResolved, win ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string RelativeCwd(string root, string cwd, string platform)
    {
        var rootResolved = FullResolve(root, platform);
        var cwdResolved = FullResolve(cwd, platform);
        var win = IsWindowsPlatform(platform);
        var comparison = win ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(rootResolved, cwdResolved, comparison))
        {
            return ".";
        }

        var prefix = rootResolved.TrimEnd('/', '\\') + Separator(platform);
        if (cwdResolved.StartsWith(prefix, comparison))
        {
            return cwdResolved[prefix.Length..];
        }

        return cwdResolved;
    }

    private static string NormalizeForCompare(string value, string platform)
    {
        return IsWindowsPlatform(platform) ? value.ToLowerInvariant() : value;
    }

    /// <summary>
    /// Resolves a directory to its canonical path so short and long Windows
    /// paths compare equal.
    /// </summary>
    private static string ResolveExistingPath(string value, string platform)
    {
        var resolved = FullResolve(value, platform);
        return Canonicalize(resolved);
    }

    private static string Canonicalize(string resolved)
    {
        try
        {
            if (File.Exists(resolved))
            {
                return new FileInfo(resolved).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? new FileInfo(resolved).FullName;
            }

            if (Directory.Exists(resolved))
            {
                return new DirectoryInfo(resolved).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? new DirectoryInfo(resolved).FullName;
            }
        }
        catch
        {
            // Fall through to the lexical path.
        }

        return resolved;
    }

    /// <summary>A bare token that exists under the cwd is canonicalized so a symlink cannot hide an escape.</summary>
    private static PathToken ResolveBareExistingToken(string token, string cwd, string platform)
    {
        if (token.Contains("://", StringComparison.Ordinal))
        {
            return PathToken.Skipped();
        }

        var resolved = CombineResolve(cwd, token, platform);
        try
        {
            if (!File.Exists(resolved) && !Directory.Exists(resolved))
            {
                return PathToken.Skipped();
            }
        }
        catch
        {
            return PathToken.Skipped();
        }

        try
        {
            return PathToken.Resolved(Canonicalize(resolved));
        }
        catch
        {
            return PathToken.Dangerous();
        }
    }

    private static bool IsDeniedWindow(string? value)
    {
        return value is not null && WindowDeny.Any(pattern => pattern.IsMatch(value));
    }

    private static bool IsTerminalWindow(string? value)
    {
        return value is not null && TerminalWindow.Any(pattern => pattern.IsMatch(value));
    }
}
