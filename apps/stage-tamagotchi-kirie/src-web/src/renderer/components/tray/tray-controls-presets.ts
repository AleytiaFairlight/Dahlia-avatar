// Static catalog behind the tray CONTROLS tab (`TrayControlsTab.vue`).
// Mirrors the Electron `ControlsTab` (sibling agent): the same quick presets
// (Basic, Fun, Custom), the same 11-tile grid plus an Add tile that routes to
// the customizer, and the same bottom preset bar. Tile actions and live
// statuses live in the tab; this file only owns the rosters so the presets
// stay data.
//
// Differences from Electron are deliberate: Kirie has no Control Strip, so
// `Customize...` and `Add` route to the controls-menu page
// (`controlsCustomizerRoute`, owned by another agent) instead of the Electron
// customizer window, and every tile id maps to a control the Kirie host or
// renderer answers today (see `../../host-context/tray-controls`).

/** Quick-control presets. `Custom` starts as a copy of Basic; the controls-menu page customizer owns future edits. */
export type TrayControlPreset = 'Basic' | 'Fun' | 'Custom'

/**
 * One quick-control tile. Labels come from i18n
 * (`tamagotchi.electron.tray.controls.tiles.<id>`, reported to the locale
 * owners); statuses stay shared (`...controls.status.*`) or proper nouns.
 */
export interface TrayControlTile {
  id: string
  icon: string
}

/** Route of the controls-menu page: the tab's customizer. Owned by another agent; the tab only links to it. */
export const controlsCustomizerRoute = '/controls-menu'

/** Daily window and voice controls. */
export const DEFAULT_BASIC_TRAY_CONTROLS: TrayControlTile[] = [
  { id: 'mic', icon: 'i-solar:microphone-3-bold' },
  { id: 'voice', icon: 'i-solar:volume-loud-bold' },
  { id: 'chat', icon: 'i-solar:chat-round-line-bold' },
  { id: 'pin', icon: 'i-solar:pin-bold' },
  { id: 'fade', icon: 'i-solar:eye-closed-bold' },
  { id: 'center', icon: 'i-solar:target-linear' },
  { id: 'hearing', icon: 'i-solar:microphone-3-linear' },
  { id: 'settings', icon: 'i-solar:settings-linear' },
  { id: 'theme', icon: 'i-lucide:contrast' },
  { id: 'refresh', icon: 'i-solar:refresh-linear' },
  { id: 'quit', icon: 'i-solar:close-circle-outline' },
]

/** Dahlia character and stage flavor. */
export const DEFAULT_FUN_TRAY_CONTROLS: TrayControlTile[] = [
  { id: 'voice-fx', icon: 'i-solar:tuning-bold' },
  { id: 'dance', icon: 'i-solar:music-note-2-bold' },
  { id: 'motion', icon: 'i-solar:running-round-bold' },
  { id: 'stickers', icon: 'i-solar:sticker-smile-circle-2-bold' },
  { id: 'speech-bubble', icon: 'i-solar:chat-round-dots-bold' },
  { id: 'mood', icon: 'i-solar:emoji-funny-square-bold' },
  { id: 'chat-bubbles', icon: 'i-solar:chat-line-linear' },
  { id: 'mic', icon: 'i-solar:microphone-3-bold' },
  { id: 'voice', icon: 'i-solar:volume-loud-bold' },
  { id: 'theme', icon: 'i-lucide:contrast' },
  { id: 'center', icon: 'i-solar:target-linear' },
]

/** Persists the selected preset across reloads (Basic, like the Electron tab default). */
export const trayControlPresetStorageKey = 'tray-controls/preset'

/** Persists the Custom preset roster. Basic and Fun stay frozen as the defaults above. */
export const trayCustomControlsStorageKey = 'tray-controls/custom-tiles'
