import { useBroadcastChannel, useLocalStorage } from '@vueuse/core'
import { defineStore } from 'pinia'
import { computed, watch } from 'vue'

export interface ControlStripButton {
  id: string
  enabled: boolean
  label: string
  icon: string
}

export type ControlStripPreset = 'Desktop' | 'Basic' | 'Fun' | 'Custom'
export type TrayControlStripPreset = 'Basic' | 'Fun' | 'Custom'

/**
 * Desktop surface buttons, grounded in Dahlia's controls-island menu.
 *
 * This fork renders `controls-island` instead of AIRI's `ControlStrip`, so the
 * Desktop preset reuses Dahlia's own control sources (the island menu items
 * and `ControlsMenuAction` ids) instead of duplicating AIRI's ControlStrip
 * button catalog, which has no renderer here.
 */
export const DEFAULT_DESKTOP_BUTTONS: ControlStripButton[] = [
  { id: 'character-voice', enabled: true, label: 'Character voice', icon: 'i-solar:volume-loud-linear' },
  { id: 'open-hearing', enabled: true, label: 'Microphone settings', icon: 'i-solar:microphone-linear' },
  { id: 'keep-on-top', enabled: true, label: 'Keep on top', icon: 'i-solar:pin-linear' },
  { id: 'fade-on-hover', enabled: true, label: 'Fade on hover', icon: 'i-ph:eye-slash' },
  { id: 'center-main-window', enabled: true, label: 'Center main window', icon: 'i-solar:align-horizontal-center-linear' },
  { id: 'settings', enabled: true, label: 'Settings', icon: 'i-solar:settings-linear' },
  { id: 'quit', enabled: true, label: 'Quit', icon: 'i-solar:logout-linear' },
]

/**
 * Tray "Basic" surface: the everyday controls.
 * Ported from dasilva333/airi (multi-surface presets).
 */
export const DEFAULT_BASIC_TRAY_BUTTONS: ControlStripButton[] = [
  { id: 'mic', enabled: true, label: 'Mic', icon: 'i-solar:microphone-3-bold' },
  { id: 'gemini-tts', enabled: true, label: 'Voice', icon: 'i-solar:volume-loud-bold' },
  { id: 'chat', enabled: true, label: 'TTS', icon: 'i-solar:chat-round-line-bold' },
  { id: 'gemini-witness', enabled: true, label: 'Vision', icon: 'i-solar:eye-bold' },
  { id: 'stage', enabled: true, label: 'Stage', icon: 'i-solar:box-bold' },
  { id: 'always-on-top', enabled: true, label: 'Sleep', icon: 'i-solar:moon-bold' },
  { id: 'actor-wardrobe', enabled: true, label: 'Outfit', icon: 'i-solar:t-shirt-bold' },
  { id: 'actor-motion-playground', enabled: true, label: 'Motion', icon: 'i-solar:running-round-bold' },
  { id: 'actor-all-emotions', enabled: true, label: 'Emotion', icon: 'i-solar:smile-circle-bold' },
  { id: 'actor-vfx', enabled: true, label: 'FX / Aura', icon: 'i-solar:stars-minimalistic-bold' },
  { id: 'caption', enabled: true, label: 'Record', icon: 'i-solar:record-circle-bold' },
]

/**
 * Tray "Fun" surface: the expressive and playful controls.
 * Ported from dasilva333/airi (multi-surface presets).
 */
export const DEFAULT_FUN_TRAY_BUTTONS: ControlStripButton[] = [
  { id: 'actor-wardrobe', enabled: true, label: 'Outfit', icon: 'i-solar:t-shirt-bold' },
  { id: 'actor-motion-playground', enabled: true, label: 'Motion', icon: 'i-solar:running-round-bold' },
  { id: 'actor-all-emotions', enabled: true, label: 'Emotion', icon: 'i-solar:smile-circle-bold' },
  { id: 'actor-vfx', enabled: true, label: 'FX / Aura', icon: 'i-solar:stars-minimalistic-bold' },
  { id: 'actor-motions', enabled: true, label: 'Dance', icon: 'i-solar:music-note-2-bold' },
  { id: 'actor-gunslinger', enabled: true, label: 'Arcade', icon: 'i-solar:gamepad-bold' },
  { id: 'actor-selfies', enabled: true, label: 'Selfie', icon: 'i-solar:camera-bold' },
  { id: 'stage-atmosphere', enabled: true, label: 'Stage FX', icon: 'i-solar:magic-stick-3-bold' },
  { id: 'actor-characters', enabled: true, label: 'Cast', icon: 'i-solar:users-group-rounded-bold' },
  { id: 'actor-macaron', enabled: true, label: 'Macaron', icon: 'i-solar:donut-bold-duotone' },
  { id: 'viewport-tactile', enabled: true, label: 'Tactile', icon: 'i-solar:heart-bold' },
]

/**
 * Multi-surface preset state with cross-window sync.
 *
 * Port of dasilva333/airi's control-strip preset layer (`refs/dasilva/main`
 * `12b955d21`), adapted for this fork: the Desktop surface is Dahlia's
 * controls-island source above, and only the preset/sync layer is carried
 * over (no ControlStrip catalog, merge logic, or analytics).
 */
export const useSettingsControlStrip = defineStore('settings-control-strip', () => {
  // Desktop surface: the button list the customizer edits under the Desktop preset.
  const buttons = useLocalStorage<ControlStripButton[]>('settings/control-strip/buttons', [...DEFAULT_DESKTOP_BUTTONS])

  // Presets & Multi-surface Control Strip Management
  const trayPreset = useLocalStorage<TrayControlStripPreset>('settings/control-strip/tray-preset', 'Basic')
  const customizerPreset = useLocalStorage<ControlStripPreset>('settings/control-strip/customizer-preset', 'Desktop')

  const basicButtons = useLocalStorage<ControlStripButton[]>('settings/control-strip/presets/basic', () => DEFAULT_BASIC_TRAY_BUTTONS.map(b => ({ ...b })))
  const funButtons = useLocalStorage<ControlStripButton[]>('settings/control-strip/presets/fun', () => DEFAULT_FUN_TRAY_BUTTONS.map(b => ({ ...b })))
  const customButtons = useLocalStorage<ControlStripButton[]>('settings/control-strip/presets/custom', () => DEFAULT_BASIC_TRAY_BUTTONS.map(b => ({ ...b })))

  interface ControlStripSyncSignal {
    type: string
    preset?: string
  }

  const { data: syncSignal, post: broadcastSync } = useBroadcastChannel<ControlStripSyncSignal, ControlStripSyncSignal>({
    name: 'dahlia:control-strip-sync',
  })

  watch(syncSignal, (signal) => {
    if (!signal)
      return
    try {
      if (signal.type === 'buttons-sync' || signal.type === 'preset-sync') {
        const storedCustom = localStorage.getItem('settings/control-strip/presets/custom')
        if (storedCustom)
          customButtons.value = JSON.parse(storedCustom)

        const storedBasic = localStorage.getItem('settings/control-strip/presets/basic')
        if (storedBasic)
          basicButtons.value = JSON.parse(storedBasic)

        const storedFun = localStorage.getItem('settings/control-strip/presets/fun')
        if (storedFun)
          funButtons.value = JSON.parse(storedFun)

        const storedDesktop = localStorage.getItem('settings/control-strip/buttons')
        if (storedDesktop)
          buttons.value = JSON.parse(storedDesktop)

        const storedTrayPreset = localStorage.getItem('settings/control-strip/tray-preset')
        if (storedTrayPreset) {
          const parsed = JSON.parse(storedTrayPreset) as TrayControlStripPreset
          if (['Basic', 'Fun', 'Custom'].includes(parsed))
            trayPreset.value = parsed
        }

        const storedCustomizerPreset = localStorage.getItem('settings/control-strip/customizer-preset')
        if (storedCustomizerPreset) {
          const parsed = JSON.parse(storedCustomizerPreset) as ControlStripPreset
          if (['Desktop', 'Basic', 'Fun', 'Custom'].includes(parsed))
            customizerPreset.value = parsed
        }
      }
    }
    catch (e) {
      console.warn('[control-strip] cross-window sync error:', e)
    }
  })

  const activeTrayButtons = computed<ControlStripButton[]>(() => {
    switch (trayPreset.value) {
      case 'Fun':
        return funButtons.value
      case 'Custom':
        return customButtons.value
      case 'Basic':
      default:
        return basicButtons.value
    }
  })

  const editingButtons = computed<ControlStripButton[]>({
    get() {
      switch (customizerPreset.value) {
        case 'Basic':
          return basicButtons.value
        case 'Fun':
          return funButtons.value
        case 'Custom':
          return customButtons.value
        case 'Desktop':
        default:
          return buttons.value
      }
    },
    set(val) {
      switch (customizerPreset.value) {
        case 'Basic':
          basicButtons.value = val
          break
        case 'Fun':
          funButtons.value = val
          break
        case 'Custom':
          customButtons.value = val
          break
        case 'Desktop':
        default:
          buttons.value = val
          break
      }
      broadcastSync({ type: 'buttons-sync', preset: customizerPreset.value })
    },
  })

  function setCustomizerPreset(preset: ControlStripPreset) {
    customizerPreset.value = preset
    broadcastSync({ type: 'preset-sync', preset })
  }

  function setTrayPreset(preset: TrayControlStripPreset) {
    trayPreset.value = preset
    broadcastSync({ type: 'preset-sync', preset })
  }

  function resetPreset(preset: ControlStripPreset) {
    switch (preset) {
      case 'Basic':
        basicButtons.value = DEFAULT_BASIC_TRAY_BUTTONS.map(b => ({ ...b }))
        break
      case 'Fun':
        funButtons.value = DEFAULT_FUN_TRAY_BUTTONS.map(b => ({ ...b }))
        break
      case 'Custom':
        customButtons.value = DEFAULT_BASIC_TRAY_BUTTONS.map(b => ({ ...b }))
        break
      case 'Desktop':
      default:
        resetButtons()
        break
    }
    broadcastSync({ type: 'buttons-sync', preset })
  }

  function resetButtons() {
    buttons.value = DEFAULT_DESKTOP_BUTTONS.map(b => ({ ...b }))
  }

  function resetState() {
    resetButtons()
    resetPreset('Basic')
    resetPreset('Fun')
    resetPreset('Custom')
  }

  return {
    buttons,
    trayPreset,
    customizerPreset,
    basicButtons,
    funButtons,
    customButtons,
    activeTrayButtons,
    editingButtons,
    setCustomizerPreset,
    setTrayPreset,
    resetPreset,
    resetButtons,
    resetState,
  }
})
