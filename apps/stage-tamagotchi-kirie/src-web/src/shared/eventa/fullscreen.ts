// Fullscreen mode + multi-window workspace contracts (Electron `shared/eventa`
// fullscreen family, owned by `main/index.ts` and `workspace/index.ts` there).
// The Kirie host answers these from `dahlia-electron-fullscreen-compat.cs`
// (in-memory mode + surface state); ids keep the Electron names so ported
// fullscreen islands and the workspace page work unchanged.
//
// The fullscreen chat mode (`ChatWindowMode 'fullscreen'`) is NOT ported yet:
// the Kirie chat stays `legacy`/`floating` (see `index.ts`), so the compat
// reports no mounted `chat` surface until that mode lands.

import type { Rectangle } from 'electron'

import { defineEventa, defineInvokeEventa } from '@moeru/eventa'

/**
 * What the fullscreen mode shows on the right, in either window that hosts it.
 *
 * - `settings`: the settings pages.
 * - `chat`: the chat, in the `fullscreen` chat mode.
 */
export type FullscreenSurfaceId = 'settings' | 'chat'
/** The surface that the fullscreen mode shows when a request names none. */
export const defaultFullscreenSurface: FullscreenSurfaceId = 'settings'

/** The state that one mounted surface hands to the next host. The surface decides what it is. */
export interface FullscreenCarriedSurface {
  id: FullscreenSurfaceId
  state?: unknown
}

/**
 * What the fullscreen mode shows, packed by one host for the next one when the window mode changes: the surfaces that
 * stay mounted with their states, and the surface in front.
 */
export interface FullscreenPack {
  surface: FullscreenSurfaceId
  surfaces: FullscreenCarriedSurface[]
}

/** What a host of the fullscreen mode shows on request: a surface and its page, or what the previous host packed. */
export interface FullscreenOpenRequest {
  surface: FullscreenSurfaceId
  route?: string
  pack?: FullscreenPack
}

/**
 * Starts the fullscreen mode of the main window. The window stops keeping its bounds in the config and leaves always on top.
 * Returns its bounds and the work area of its display, so the page can plan the move.
 */
export const electronMainWindowEnterFullscreen = defineInvokeEventa<{ bounds: Rectangle, workArea: Rectangle }>('eventa:invoke:electron:windows:main:fullscreen:enter')
/** The control points of a CSS `cubic-bezier()` curve, so a window glide can move with a CSS transition. */
export type FullscreenGlideCurve = [x1: number, y1: number, x2: number, y2: number]
/**
 * Sets the main window bounds in fullscreen mode. With a duration, the window keeps its size and glides to the position
 * along `curve` after `delay`, and the call resolves when the glide ends.
 */
export const electronMainWindowSetFullscreenBounds = defineInvokeEventa<void, { bounds: Rectangle, duration?: number, delay?: number, curve?: FullscreenGlideCurve }>('eventa:invoke:electron:windows:main:fullscreen:bounds')
/**
 * Reports what the page shows on the right and which surfaces it keeps mounted, or nothing once fullscreen mode
 * closes. The host shows the same surface after a reload, and collects the chat draft from a mounted chat.
 */
export const electronFullscreenSurfaceChanged = defineInvokeEventa<void, { surface?: FullscreenSurfaceId, mounted: FullscreenSurfaceId[] }>('eventa:invoke:electron:fullscreen:surface-changed')
/**
 * Reads whether the main window is in fullscreen mode. A page that loads while it is, after a reload for example,
 * shows the fullscreen mode at once. Returns the bounds before fullscreen, the work area, and the surface.
 */
export const electronMainWindowGetFullscreenState = defineInvokeEventa<{ home: Rectangle, workArea: Rectangle, surface?: FullscreenSurfaceId } | undefined>('eventa:invoke:electron:windows:main:fullscreen:state')
/**
 * Reads what the window of the `multi-window` mode opened for. Its page asks when it mounts, because the request came
 * before the page could hear it. After a reload of the page, it returns the surface that the page showed.
 */
export const electronWorkspaceWindowGetOpenRequest = defineInvokeEventa<FullscreenOpenRequest | undefined>('eventa:invoke:electron:windows:workspace:open-request')
/**
 * Ends the fullscreen mode of the window. The main window returns to the bounds and the always-on-top state that it had
 * before, and the window of the `multi-window` mode closes. The host logs `reason`.
 */
export const electronFullscreenExit = defineInvokeEventa<void, { reason: string }>('eventa:invoke:electron:fullscreen:exit')
/**
 * Where the fullscreen mode shows, as the user chose in the experiments.
 *
 * - `off`: nowhere. Settings open in the settings window, and no chat uses the fullscreen mode.
 * - `single-window`: in the main window, which grows over its display.
 * - `multi-window`: in a window of its own. The main window stays on the desktop as it is.
 */
export type FullscreenMode = 'off' | 'single-window' | 'multi-window'
/**
 * Reports the fullscreen mode that the user chose. The host treats it as `off` until the main window page
 * reports. Settings and the fullscreen chat open where the mode says. When the mode goes off, the call resolves after
 * a chat in the fullscreen mode has moved to the default mode.
 */
export const electronFullscreenSetMode = defineInvokeEventa<void, { mode: FullscreenMode }>('eventa:invoke:electron:fullscreen:mode')
/**
 * Asks the page of a window that hosts the fullscreen mode to show a surface. Settings entry points and the fullscreen
 * chat mode send it while the experiment is on. With `pack`, the page shows what the previous host packed instead.
 */
export const electronFullscreenOpen = defineEventa<FullscreenOpenRequest>('eventa:event:electron:fullscreen:open')
/**
 * Asks the page of a host to close the mode, for a chat mode switch that leaves the
 * fullscreen chat. The new chat window holds the draft by then.
 */
export const electronFullscreenClose = defineEventa('eventa:event:electron:fullscreen:close')
/** Asks the page of a host what the mode shows, packed for the next host. Answers `undefined` while the mode is closed. */
export const electronFullscreenPack = defineInvokeEventa<FullscreenPack | undefined>('eventa:invoke:electron:fullscreen:pack')
/**
 * Asks the page of a host to close the mode the way its island does, so a page with unsaved changes can stop it.
 * Answers whether the mode closes.
 */
export const electronFullscreenRequestClose = defineInvokeEventa<boolean>('eventa:invoke:electron:fullscreen:request-close')
