// Controls-menu (app menu of the controls island) contracts (Electron
// `windows/controls-menu`). The Kirie host answers these from
// `dahlia-electron-controls-menu-compat.cs`; ids keep the Electron names.

import type { Rectangle } from 'electron'

import { defineInvokeEventa } from '@moeru/eventa'

/**
 * Where the app menu of the controls island opens, and the state of the main window that the menu shows. The menu opens
 * on `side` of the anchor, aligned to its `align` edge, away from the screen corner that the island docks to.
 */
export interface ControlsMenuRequest {
  /**
   * The more button of the island, in CSS pixels. The island sends it in the page coordinates of the main window. The
   * host passes it on in the page coordinates of the menu window.
   */
  anchor: Rectangle
  side: 'left' | 'right'
  align: 'start' | 'end'
}
/**
 * What the main window does after the menu closes. The menu window cannot do these itself.
 *
 * - `open-hearing`: opens Hearing controls, which the microphone button opens too.
 * - `center-main-window`: moves the main window to the center of its display.
 */
export type ControlsMenuAction = 'open-hearing' | 'center-main-window'
/**
 * Opens the app menu in a window of its own, so the menu can extend past the main window. The main window sends it.
 * Resolves when the menu closes, with the action that the user chose, or `undefined`. Rejects when the menu window
 * closes or cannot show.
 */
export const electronControlsMenuOpen = defineInvokeEventa<ControlsMenuAction | undefined, ControlsMenuRequest>('eventa:invoke:electron:windows:controls-menu:open')
/**
 * Asks the menu page to open the menu at the anchor. The host shows the window after the page answers, so the
 * first frame holds the open menu.
 */
export const electronControlsMenuShow = defineInvokeEventa<void, ControlsMenuRequest>('eventa:invoke:electron:windows:controls-menu:show')
/** Tells the host that the menu page can take requests. The first request waits for it. */
export const electronControlsMenuPageMounted = defineInvokeEventa<void>('eventa:invoke:electron:windows:controls-menu:page-mounted')
/**
 * Tells the host that the menu closed and its exit animation ended, with the action that the user chose. The
 * host hides the window and answers the open request.
 */
export const electronControlsMenuClosed = defineInvokeEventa<void, ControlsMenuAction | undefined>('eventa:invoke:electron:windows:controls-menu:closed')
