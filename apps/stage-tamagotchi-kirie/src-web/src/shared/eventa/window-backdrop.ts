// Native window-backdrop contracts (Electron `shared/eventa/window-backdrop`
// + `@proj-airi/electron-native-backdrop`). The Kirie host answers these from
// `dahlia-electron-window-backdrop-compat.cs` (unsupported until native
// composition lands); ids keep the Electron names.

import { defineInvokeEventa } from '@moeru/eventa'

/** A backdrop region the renderer asks the host to compose natively, in viewport CSS pixels. */
export interface ElectronBackdropRegion {
  x: number
  y: number
  width: number
  height: number
  /** Corner radius in CSS pixels. */
  radius?: number
}

/** The renderer keeps its readable CSS surface until native composition succeeds. */
export type ElectronWindowBackdropStatus
  = | { state: 'active' }
    | { state: 'unsupported' | 'failed', reason: string }

/**
 * Replaces the requesting window's material regions. An empty list removes all regions.
 * Rectangles use viewport CSS pixels; the host converts them at the current page zoom.
 */
export const electronWindowBackdropUpdate = defineInvokeEventa<ElectronWindowBackdropStatus, { regions: ElectronBackdropRegion[] }>('eventa:invoke:electron:window:backdrop:update')
