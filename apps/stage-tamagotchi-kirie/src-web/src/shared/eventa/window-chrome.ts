// Window chrome: the self-drawn title bar contract (Electron `shared/eventa`
// `electronWindow*` family). The Kirie host answers these per window from
// `dahlia-electron-window-chrome-compat.cs`; ids keep the Electron names so
// ported `Window/TitleBar.vue` and `window-controls` callers work unchanged.

import { defineEventa, defineInvokeEventa } from '@moeru/eventa'

/** What the self-drawn title bar shows for its window. The host owns these values. */
export interface ElectronWindowControlsState {
  /** The system draws the window buttons, so the title bar draws none and leaves room for them. Only true on macOS. */
  systemControls: boolean
  /** On macOS, the traffic lights hide in fullscreen, so the title bar stops leaving room for them. */
  fullscreen: boolean
  /** Selects the restore or the maximize button. */
  maximized: boolean
  /** Hides the minimize button when false. Linux always reports true. */
  minimizable: boolean
  /** Hides the maximize button when false. Linux always reports true. */
  maximizable: boolean
  /** Hides the close button when false. */
  closable: boolean
}

export const electronWindowClose = defineInvokeEventa<void>('eventa:invoke:electron:window:close')
export const electronWindowMinimize = defineInvokeEventa<void>('eventa:invoke:electron:window:minimize')
export const electronWindowToggleMaximize = defineInvokeEventa<void>('eventa:invoke:electron:window:toggle-maximize')

export const electronGetWindowControlsState = defineInvokeEventa<ElectronWindowControlsState>('eventa:invoke:electron:window:get-controls-state')
/**
 * Centers the macOS traffic lights on a title bar that is not 44px high, for example the tab bar of a workbench.
 * Without `centerY`, the traffic lights go back to the position that the window was created with.
 * Other platforms ignore it.
 */
export const electronWindowCenterSystemControls = defineInvokeEventa<void, { centerY?: number }>('eventa:invoke:electron:window:center-system-controls')
export const electronWindowControlsStateChanged = defineEventa<ElectronWindowControlsState>('eventa:event:electron:window:controls-state-changed')
