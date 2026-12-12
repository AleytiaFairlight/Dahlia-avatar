# computer-use-mcp

This package executes desktop, terminal, browser, and workflow operations for Dahlia. On Windows it uses the AUV Runner for native observation and input; Terminal remains the process-launch lane.
Dahlia owns planning and the Desktop Host approval in the chat.
This package owns execution, workflow steps, trace, and the service approval mode.

## Why This Exists

This package exists because AIRI already has many useful pieces in the monorepo —
providers, chat UX, MCP attachment, desktop app surfaces, browser integrations,
tool bridges, and workflow-related logic — but those pieces are still too easy to
use as isolated features instead of one coherent agent system.

`computer-use-mcp` is the missing execution substrate for that gap.

The current goal is not to add "another computer use demo". The goal is to give
AIRI a unified way to:

- observe the current desktop or browser state
- choose the right execution surface for the task
- run deterministic actions through tools and terminal commands
- keep approvals, trace, and audit artifacts attached to the run
- compose those actions into repeatable workflows instead of one-off demos

In short:

- AIRI remains the control plane and agent shell
- `computer-use-mcp` is the local execution and workflow substrate
- the value is in orchestration, not in cursor movement by itself

## What It Is

This package is no longer positioned as a generic remote computer-use experiment.
The current v1 shape is:

- AIRI keeps the control plane:
  - MCP tool surface
  - approval queue protocol
  - audit log
  - trace history
  - screenshot persistence
- `computer-use-mcp` provides a local desktop execution layer:
  - window observation
  - screenshots
  - app activation and focus
  - AUV-backed mouse/keyboard injection on Windows
  - background terminal command execution
- AIRI desktop adds a native approval adapter:
  - `approval_required` still comes from MCP
  - Electron shows a native dialog
  - AIRI automatically calls approve/reject on the user's behalf

The intended story is:

- AIRI uses tools first
- visual observation is supplementary, not the primary execution path
- terminal commands are executed by a background shell runner, not by scripting Terminal tabs
- desktop/Electron/native apps and browser DOM are treated as different execution surfaces

## Why It Is Not "Just A Mouse Toy"

This package should not be understood as a coordinate-replay automation toy.

What makes it different:

- it exposes an MCP tool surface instead of a one-off macro recorder
- it keeps action policy, approval, trace history, and audit output per run
- it distinguishes between desktop control and browser DOM control instead of forcing everything through blind clicks
- it prefers deterministic execution paths (`terminal_exec`, workflows, `browser_dom_*`) before raw coordinate actions
- it is designed to be called by AIRI automatically as part of a task flow, not merely driven by a human demo operator

That means the package is useful only when it helps AIRI turn scattered local
capabilities into one observable, controllable task system.

## Current Executor Modes

- `dry-run`
  - default
  - never injects input
  - still captures best-effort local screenshots for debugging
- `auv`
  - current Windows primary backend
  - each mutation keeps the Host approval gate and a fresh target-window binding
- `auv-wayland`
  - current Linux Wayland primary backend
- `macos-local`
  - legacy local backend
  - window observation via `NSWorkspace + CGWindowList`
  - input injection via Swift + Quartz `CGEvent`
  - app open/focus via `open -a` and `activate`
- `linux-x11`
  - retained as a legacy experimental backend
  - not the main v1 story anymore

## Tool Surface

The support matrix describes the tools that each backend exposes to a direct MCP client.
Stage Chat exposure follows the [Desktop Host policy](../../packages/stage-ui/README.md#mcp-tool-exposure).
The service approval rules apply separately.

- **Supported**: all tools are fully supported.
- **Partial**: some tools or features are missing or do not work on that platform.
- **Unsupported**: no tool is supported.

| Tool group | `auv` | `auv-wayland` |
| --- | --- | --- |
| [Computer observation, control, and verification](#computer-observation-control-and-verification) | ✅️ Supported | 🚧 Partial: no desktop input, window grounding, or app and title checks. |
| [Desktop observation and control](#desktop-observation-and-control) | 🚧 Partial: app activation requires an existing window. It cannot launch an app. | ⛔️ Unsupported |
| [Native accessibility](#native-accessibility) | 🚧 Partial: both tools require macOS. | ⛔️ Unsupported |
| [Display geometry](#display-geometry) | 🚧 Partial: both tools require macOS. | ⛔️ Unsupported |
| [Terminal orchestration](#terminal-orchestration) | ✅️ Supported | ✅️ Supported |
| [Interactive terminal (PTY)](#interactive-terminal-pty) | ✅️ Supported | ✅️ Supported |
| [Clipboard bridge](#clipboard-bridge) | 🚧 Partial: clipboard reads and writes have no native Windows implementation. | ⛔️ Unsupported |
| [Browser DOM bridge](#browser-dom-bridge) | ✅️ Supported | ⛔️ Unsupported |
| [Chrome interaction via CDP (Chrome DevTools Protocol)](#chrome-interaction-via-cdp-chrome-devtools-protocol) | ✅️ Supported | ✅️ Supported |
| [Chrome session management](#chrome-session-management) | 🚧 Partial: session setup uses macOS commands. | 🚧 Partial: session setup uses macOS commands. |
| [Approval and audit helpers](#approval-and-audit-helpers) | ✅️ Supported | ⛔️ Unsupported |
| [Workflow orchestration](#workflow-orchestration) | 🚧 Partial: workspace opening and validation use Finder. | ⛔️ Unsupported |
| [VS Code orchestration](#vs-code-orchestration) | 🚧 Partial: CLI discovery and opening depend on `which`, which is not a standard Windows command. | ⛔️ Unsupported |
| [Task memory](#task-memory) | ✅️ Supported | ⛔️ Unsupported |

### Computer observation, control, and verification

- `computer_observe`
- `computer_act`
- `computer_verify`

On Wayland, observation returns grounding text and a display screenshot when capture succeeds. It does not enumerate native windows.
When capture fails and Chrome data is unavailable, observation returns the capture error.
If the screenshot times out, observation can still return Chrome data. If the caller cancels, the service discards the observation.
Wayland has no native accessibility tree, so observation omits its staleness warning.
`includeChrome` adds page information when CDP is available. Observation does not launch Chrome.
Pass an empty `arguments` object to use the default observation options.
On backends other than Wayland, if capture fails, observation returns text without an image and keeps the last successful screenshot in the cache.
On Wayland, `screenshot_ready` is the only supported verification check. It requests a screenshot and returns PNG metadata. AUV can reuse a frame.
Wayland observation and verification allow 120 seconds by default for capture, including Portal consent. Set `COMPUTER_USE_TIMEOUT_MS` to override this deadline.

### Desktop observation and control

- `desktop_get_capabilities`
- `desktop_get_state`
- `desktop_observe_windows`
- `desktop_screenshot`
- `desktop_open_app`
- `desktop_focus_app`
- `desktop_click`
- `desktop_type_text`
- `desktop_press_keys`
- `desktop_scroll`
- `desktop_wait`

### Native accessibility

- `accessibility_snapshot`
- `accessibility_find_element`

### Display geometry

- `display_enumerate`
- `display_identify_point`

### Terminal orchestration

- `terminal_exec`
- `terminal_get_state`
- `terminal_reset_state`

### Interactive terminal (PTY)

- `pty_get_status`
- `pty_create`
- `pty_send_input`
- `pty_read_screen`
- `pty_resize`
- `pty_destroy`
- `pty_write` (alias for `pty_send_input`)

PTY sessions require `node-pty`. The tools stay in the catalog if it fails to load.

### Clipboard bridge

- `secret_read_env_value`
- `clipboard_read_text`
- `clipboard_write_text`

### Browser DOM bridge

- `browser_agent_get_status`
- `browser_agent_run`
- `browser_dom_get_bridge_status`
- `browser_dom_get_active_tab`
- `browser_dom_read_page`
- `browser_dom_find_elements`
- `browser_dom_click`
- `browser_dom_read_input_value`
- `browser_dom_set_input_value`
- `browser_dom_check_checkbox`
- `browser_dom_select_option`
- `browser_dom_wait_for_element`
- `browser_dom_get_element_attributes`
- `browser_dom_get_computed_styles`
- `browser_dom_trigger_event`

### Chrome interaction via CDP (Chrome DevTools Protocol)

- `browser_cdp_connect`
- `browser_cdp_status`
- `browser_cdp_accessibility_snapshot`
- `browser_cdp_collect_elements`
- `browser_cdp_screenshot`
- `browser_cdp_evaluate`
- `browser_cdp_navigate`

The tools connect to the first debuggable page at `http://localhost:9222` by default.
If Chromium uses a different port, pass `cdpUrl` on each call that connects to it.
Evaluation and navigation require `COMPUTER_USE_APPROVAL_MODE=never`, which turns off action approval for the server.
Example of running Chromium with a separate profile and a local DevTools port:

```sh
chromium --user-data-dir="$(mktemp -d)" --remote-debugging-port=9222 about:blank
```

### Chrome session management

- `desktop_ensure_chrome`

### Approval and audit helpers

The action executor writes a dispatch marker before it calls a backend.
A cancellation before backend dispatch settles the marker as a refusal.
Failures and timeouts with an unknown dispatch outcome keep their markers across a service restart.
The tool result and its audit record share the same execution outcome.
Read these markers in `desktop_get_session_trace` or `terminal_get_state`.
Restart only restores audit status.


- `desktop_list_pending_actions`
- `desktop_approve_pending_action`
- `desktop_reject_pending_action`
- `desktop_get_session_trace`

### Workflow orchestration

- `workflow_open_workspace`
  - reveals a workspace in Finder and opens it in the configured IDE
- `workflow_validate_workspace`
  - opens the workspace, confirms `pwd`, inspects local changes, and runs a validation command such as `pnpm typecheck`
- `workflow_run_tests`
  - runs a test command from the workspace root
- `workflow_inspect_failure`
  - focuses the IDE and re-runs or inspects a failing command path
- `workflow_browse_and_act`
  - generic browse-and-act flow for app observation and follow-up actions
- `workflow_resume`
  - resumes a workflow that paused on `approval_required`

### VS Code orchestration

- `vscode_resolve_code_cli`
- `vscode_open_workspace`
- `vscode_open_file`
- `vscode_run_task`
- `vscode_list_problems`

### Task memory

- `task_memory_get`
- `task_memory_update`
- `task_memory_clear`

## Authorization

The Desktop Host and this service use different approval settings.
One list does not replace the other.

The Host settings are `ask`, `auto`, and `full`.
They live in the desktop app and are documented in `apps/stage-tamagotchi/README.md`.
A direct MCP client does not receive that approval.

This service reads `COMPUTER_USE_APPROVAL_MODE`:

The desktop policy boundary is intentionally narrow and explicit:
- `actions` is the default. Mutating actions and terminal commands require approval.
- `all` requires approval for a broader set of operations.
- `never` is an explicit operator setting. It turns action approval off, including arbitrary shell commands. It does not sandbox Terminal, PTY, or CDP.

In `actions` and `all`, a caller cannot approve its own pending action or claim an approved workflow continuation.
Workflow `autoApprove` cannot weaken the server mode.
Unrestricted CDP evaluation, navigation, and delegated browser execution stay closed while the server requires approval.
`desktop_approve_pending_action` returns denied in those modes.
These restrictions are not the Desktop Host approval.

## Execution records

Each action keeps four records separate.
`modelDecision` is the tool and arguments the model selected.
`authorization` is the policy or Host decision.
`execution` records whether the operation was dispatched and delivered.
`businessVerification` records whether the application state matches the user goal.
`contextCompaction` belongs to Core Agent, not to this package.

A delivered input is not business completion.
A command exit code of 0 is not business completion.
`execution.status` of `delivered` does not set `businessVerification.status` to `verified`.
If the response is lost after dispatch, `execution.status` is `unknown` and `doNotReplay` is true.
Another dispatch waits for a fresh observation.

`computer_verify` checks the foreground application, the window title, or PNG markers in a new capture.
These checks leave `businessVerification.status` at `unknown`.
`record_found` identifies an execution ID in the current session trace.
An unavailable foreground observation returns an error.

`screenshot_ready` reports metadata about the PNG header, final chunk, and dimensions. Image decoding stays unverified.
On `linux-x11`, this check leaves runner taint in place.
Use `computer_observe` to receive current screen pixels and refresh the screenshot for action preflight.

## Execution lifecycle

Shell execution is not a sandbox.
Approval freezes argv and the spawn directory.
It does not freeze referenced scripts or their dependencies.
A Terminal command is not a persistent interactive shell.
The Terminal runner and the desktop executor are independent.
Command exit and output drain are separate lifecycle events.
Cancellation does not undo side effects.
Cancellation also does not prove that dispatch never happened.
On Windows, termination covers the direct shell process.
Cleanup of descendant processes is not proven.
PTY authorization is separate from ordinary command authorization.

- global screen coordinates are allowed for UI actions
- `allowApps` is not used as a hard gate for click/type/scroll
- `denyApps` still blocks sensitive foreground apps
- `COMPUTER_USE_OPENABLE_APPS` only gates `desktop_open_app` and `desktop_focus_app`
- Dahlia itself is in the default deny list to avoid self-operation
- terminal commands require approval in `actions` and `all` modes
- app open/focus requires approval in `actions` and `all` modes
- click/type/press/scroll still use per-action approval

`never` is an explicit operator configuration. It disables action approval, including for arbitrary shell commands.
The desktop executor does not sandbox Terminal, PTY, or CDP. `dry-run` only describes desktop input.
The AUV backend executes through the app-owned daemon and refuses stale, placeholder, or cross-window mutation attempts. Terminal uses its own runner and is still the route for launching a process that has no existing window.

In `actions` and `all`, MCP callers cannot approve their own pending actions or claim approved workflow continuation.
Workflow `autoApprove` cannot weaken the server configuration.
Unrestricted CDP evaluation, navigation, and delegated browser execution stay disabled while the server requires approval.
These restrictions do not implement a trusted human approval interface.

## Environment Variables

Core:

- `COMPUTER_USE_EXECUTOR`
  - `dry-run`, `auv`, `auv-wayland`, `macos-local`, or `linux-x11`
- `COMPUTER_USE_AUV_BINARY_PATH`
  - optional path override for the Windows AUV executable
- `COMPUTER_USE_AUV_STORE_ROOT`
  - defaults to `<COMPUTER_USE_SESSION_ROOT>/auv`
- `COMPUTER_USE_AUV_STARTUP_TIMEOUT_MS`, `COMPUTER_USE_AUV_SHUTDOWN_TIMEOUT_MS`
  - daemon lifecycle deadlines; defaults are 10000 ms and 5000 ms
- `COMPUTER_USE_APPROVAL_MODE`
  - `actions` (default), `all`, `never`
- `COMPUTER_USE_SESSION_ROOT`
  - local output directory for screenshots and `audit.jsonl`
- `COMPUTER_USE_TIMEOUT_MS`
- `COMPUTER_USE_DEFAULT_CAPTURE_AFTER`
- `COMPUTER_USE_MAX_OPERATIONS`
- `COMPUTER_USE_MAX_OPERATION_UNITS`
- `COMPUTER_USE_MAX_PENDING_ACTIONS`

Host control:

- `AIRI_TRUSTED_TERMINAL` and `AIRI_HOST_TERMINAL_NONCE`
  - private Terminal approval connection. It only authorizes `terminal_exec`.
- `AIRI_TRUSTED_COMPUTER_USE` and `AIRI_HOST_COMPUTER_USE_NONCE`
  - private Computer Use approval connection. It authorizes approved desktop and browser mutations without requiring Terminal control.

Desktop orchestration:

- `COMPUTER_USE_OPENABLE_APPS`
  - default `Terminal,Cursor,Google Chrome`
- `COMPUTER_USE_DENY_APPS`
  - default includes `1Password`, `Keychain`, `System Settings`, `Activity Monitor`, `AIRI`
- `COMPUTER_USE_DENY_WINDOW_TITLES`
- `COMPUTER_USE_TERMINAL_SHELL`
  - default current shell, otherwise `/bin/zsh`
- `COMPUTER_USE_ALLOWED_BOUNDS`
  - optional global coordinate clamp

Browser DOM bridge:

- `COMPUTER_USE_BROWSER_DOM_BRIDGE_ENABLED`
  - default `true`
- `COMPUTER_USE_BROWSER_DOM_BRIDGE_HOST`
  - default `127.0.0.1`
- `COMPUTER_USE_BROWSER_DOM_BRIDGE_PORT`
  - default `8765`
- `COMPUTER_USE_BROWSER_DOM_BRIDGE_TIMEOUT_MS`
  - default `10000`

Autonomous browser agent:

- `COMPUTER_USE_BROWSER_AGENT_ROOT`
  - optional override for the embedded browser-agent workspace under `src/bin/computer_use`
- `COMPUTER_USE_PYTHON`
  - optional python executable override for `browser_agent_run`; defaults to the embedded `.venv/bin/python` when present, otherwise `python3`

Legacy remote runner:

- `COMPUTER_USE_REMOTE_SSH_HOST`
- `COMPUTER_USE_REMOTE_SSH_USER`
- `COMPUTER_USE_REMOTE_SSH_PORT`
- `COMPUTER_USE_REMOTE_RUNNER_COMMAND`
- `COMPUTER_USE_REMOTE_DISPLAY_SIZE`
- `COMPUTER_USE_REMOTE_OBSERVATION_BASE_URL`
- `COMPUTER_USE_REMOTE_OBSERVATION_SERVE_PORT`
- `COMPUTER_USE_REMOTE_OBSERVATION_TOKEN`

Binary overrides:

- `COMPUTER_USE_SWIFT_BINARY`
- `COMPUTER_USE_OSASCRIPT_BINARY`
- `COMPUTER_USE_SCREENSHOT_BINARY`
- `COMPUTER_USE_OPEN_BINARY`
- `COMPUTER_USE_SSH_BINARY`
- `COMPUTER_USE_TAR_BINARY`

## AIRI Integration

AIRI still connects through `mcp.json`.
Example Windows AUV entry:

```json
{
  "mcpServers": {
    "computer_use": {
      "command": "pnpm",
      "args": [
        "-F",
        "@proj-airi/computer-use-mcp",
        "start"
      ],
      "cwd": "/path/to/your/airi/repo",
      "env": {
        "COMPUTER_USE_EXECUTOR": "auv",
        "COMPUTER_USE_APPROVAL_MODE": "actions",
        "COMPUTER_USE_OPENABLE_APPS": "Terminal,Cursor,Google Chrome"
      }
    }
  }
}
```

The Desktop Host binds a private credential and asks the owner in its own chat.
An external MCP client does not receive that approval.
In `actions` and `all`, `desktop_approve_pending_action` still returns denied.
External MCP clients still need their own trusted adapter before `actions` or `all` can dispatch approved mutations.
Keep approved writes closed until a trusted host adapter binds identity, target, cancellation, and actual execution settlement.

For browser DOM automation, `computer-use-mcp` also exposes a local WebSocket bridge that matches the user's Chrome extension bridge pattern:

1. `computer-use-mcp` listens on `ws://127.0.0.1:8765` by default
2. the unpacked browser extension background service worker connects to that socket
3. AIRI can then call `browser_dom_*` MCP tools against the active browser tab

If you override `COMPUTER_USE_BROWSER_DOM_BRIDGE_HOST` or
`COMPUTER_USE_BROWSER_DOM_BRIDGE_PORT`, mirror the same endpoint in the Chrome
extension via `chrome.storage.local.set({ browserDomBridgeHost, browserDomBridgePort })`
so the background worker reconnects to the correct socket.

Use the two surfaces differently:

- `desktop_*` for AIRI itself, native macOS apps, Electron windows, Finder, Terminal, VS Code
- `browser_dom_*` for real browser pages, cross-frame DOM reads, form filling, selector-based interaction, and iframe-heavy flows
- `browser_agent_run` for goal-driven browser tasks where AIRI should delegate the web exploration loop instead of manually hard-coding each browser step

## Validation Commands

- `pnpm -F @proj-airi/computer-use-mcp typecheck`
- `pnpm -F @proj-airi/computer-use-mcp test`
- `pnpm -F @proj-airi/computer-use-mcp smoke:stdio`
- `pnpm -F @proj-airi/computer-use-mcp smoke:macos`
- `pnpm -F @proj-airi/computer-use-mcp e2e:airi-chat`
- `pnpm -F @proj-airi/computer-use-mcp e2e:airi-discord`

Legacy remote validation remains available:

- `pnpm -F @proj-airi/computer-use-mcp bootstrap:remote`
- `pnpm -F @proj-airi/computer-use-mcp smoke:remote`

## Demo Story To Record

If you want to record a convincing demo, show the system as an orchestrated task
runner instead of a flashy cursor dance.

Recommended recording structure:

1. Show the AIRI desktop window, a terminal, and the generated report directory.
2. Start the local AIRI desktop app and the `computer-use-mcp` service.
3. Show that AIRI can call the MCP tools automatically instead of only listing them.
4. Demonstrate one short task that exercises the full loop:
  - observe state
  - execute a tool or workflow
  - produce a visible result
  - persist trace / audit / screenshots
5. End by opening the generated `report.json`, `audit.jsonl`, or screenshots so the demo finishes with evidence rather than just screen motion.

Good first demos:

- open a workspace, confirm `pwd`, inspect local changes, and run `pnpm typecheck`
- create and run a Python hello-world project through `terminal_exec`
- use desktop control for AIRI or native apps and use `browser_dom_*` only when the task truly moves into a browser page

### Discord integration demo

For a management-readable AIRI demo, the Discord settings flow is more representative than a generic hello-world reply:

1. start AIRI desktop and `integrations/discord-bot`
2. open `/settings/modules/messaging-discord`
3. enable the module and save settings
4. verify that the Discord bot receives the forwarded config from AIRI and reconnects itself
5. finish by opening `report.json`, screenshots, audit log, and `discord-bot.log`

Notes:

- for a pure local-secret run, set `AIRI_E2E_DISCORD_TOKEN`
- for a more agentic run, set `AIRI_E2E_DISCORD_TOKEN_SOURCE=portal` or `auto` and let AIRI retrieve the token from the live browser / Discord Developer Portal session
- `clipboard_read_text` / `clipboard_write_text` are the intended bridge when AIRI must move a copied token from the browser back into AIRI settings
- the observable harness keeps the token out of the desktop audit trail by applying the secret through the renderer instead of typing it through Quartz key events
- if you only want to validate the AIRI → Discord bot configuration plumbing without a real token, set `AIRI_E2E_DISCORD_ALLOW_LOGIN_FAILURE=true`

Less convincing demos:

- long videos of coordinate clicking with no trace output
- browser form-filling done only by screen coordinates when DOM tools were available
- tasks that cannot explain afterwards what the agent observed, executed, or verified

## Known Limits

- macOS only for the main v1 path
- no accessibility tree grounding yet
- PTY/TUI terminal support is product-supported on the self-acquire mainline; legacy outward terminal reroute remains secondary
- no multi-monitor orchestration policy yet
- global coordinates are allowed, so the safety boundary is approval + audit, not strict app isolation
