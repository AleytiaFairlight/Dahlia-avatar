<script setup lang="ts">
import type { DahliaVoiceEffect } from '@proj-airi/stage-ui/libs/dahlia-voice-effects'

import { useStopSpeakingButton } from '@proj-airi/stage-layouts/composables/useStopSpeakingButton'
import { DAHLIA_CHAT_BUBBLES_KEY } from '@proj-airi/stage-ui/libs/dahlia-chat-bubbles'
import { DAHLIA_MOOD_BUBBLES_KEY } from '@proj-airi/stage-ui/libs/dahlia-mood-bubbles'
import { DAHLIA_DESKTOP_STICKERS_KEY } from '@proj-airi/stage-ui/libs/dahlia-sticker-slap'
import { DAHLIA_VOICE_EFFECT_KEY, DAHLIA_VOICE_EFFECTS } from '@proj-airi/stage-ui/libs/dahlia-voice-effects'
import { DAHLIA_ANIMATION_IDLE_KEY } from '@proj-airi/stage-ui-three/dahlia-animations'
import { DAHLIA_DANCE_KEY } from '@proj-airi/stage-ui-three/dahlia-dance'
import { DAHLIA_SPEECH_BUBBLE_KEY } from '@proj-airi/stage-ui-three/dahlia-speech-bubble'
import { useSettings, useSettingsAudioDevice } from '@proj-airi/stage-ui/stores/settings'
import { useTheme } from '@proj-airi/ui'
import { useLocalStorage } from '@vueuse/core'
import { storeToRefs } from 'pinia'
import { computed, onMounted, onScopeDispose, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'

import { createPlaybackSpeakingReader } from '../../composables/playback-speaking-reader'
import { useHostTrayControls } from '../../host-context/tray-controls'
import { useControlsIslandStore } from '../../stores/controls-island'

import type { TrayControlPreset } from './tray-controls-presets'

import {
  controlsCustomizerRoute,
  DEFAULT_BASIC_TRAY_CONTROLS,
  DEFAULT_FUN_TRAY_CONTROLS,
  trayCustomControlsStorageKey,
  trayControlPresetStorageKey,
} from './tray-controls-presets'

// Tray CONTROLS tab: quick presets plus customizer routing. Mirrors the
// Electron `ControlsTab` (sibling agent) — the same header banner, 11-tile
// grid plus Add tile, and bottom Basic | Fun | Custom preset bar — with tiles
// wired to controls the Kirie host or renderer answers today (see
// `../../host-context/tray-controls`). `Customize...` and `Add` only link to
// the controls-menu page route: that page is another agent's.

const { t } = useI18n()
const trayControls = useHostTrayControls()

const settingsStore = useSettings()
const settingsAudioDeviceStore = useSettingsAudioDevice()
const controlsIslandStore = useControlsIslandStore()
const { alwaysOnTop } = storeToRefs(settingsStore)
const { enabled: microphoneEnabled } = storeToRefs(settingsAudioDeviceStore)
const { themeMode, switchToNextTheme } = useTheme()

const { speechMuted, toggleSpeechMuted } = useStopSpeakingButton({
  resolveSpeakingState: createPlaybackSpeakingReader(),
})

// Dahlia feature flags are localStorage-backed and cross-window reactive (the
// stage and the settings page answer storage events), so the tray tab flips
// them directly with no host call.
const voiceEffect = useLocalStorage<DahliaVoiceEffect>(DAHLIA_VOICE_EFFECT_KEY, 'none')
const danceToMusic = useLocalStorage(DAHLIA_DANCE_KEY, true)
const idleAnimations = useLocalStorage(DAHLIA_ANIMATION_IDLE_KEY, true)
const desktopStickers = useLocalStorage(DAHLIA_DESKTOP_STICKERS_KEY, true)
const speechBubble = useLocalStorage(DAHLIA_SPEECH_BUBBLE_KEY, true)
const moodBubbles = useLocalStorage(DAHLIA_MOOD_BUBBLES_KEY, true)
const chatBubbles = useLocalStorage(DAHLIA_CHAT_BUBBLES_KEY, true)

const activePreset = useLocalStorage<TrayControlPreset>(trayControlPresetStorageKey, 'Basic')
const customTiles = useLocalStorage(trayCustomControlsStorageKey, DEFAULT_BASIC_TRAY_CONTROLS.map(tile => ({ ...tile })))

const currentTiles = computed(() => {
  if (activePreset.value === 'Fun')
    return DEFAULT_FUN_TRAY_CONTROLS
  if (activePreset.value === 'Custom')
    return customTiles.value
  return DEFAULT_BASIC_TRAY_CONTROLS
})

// The chat tile lights while the floating chat is unfolded, like the island
// chat button. The legacy chat window has no pressed state.
const chatFloatingShown = shallowRef(false)
const stopChatButtonStateChanged = trayControls.onChatButtonStateChanged((state) => {
  chatFloatingShown.value = state.mode === 'floating' && state.floatingShown
})
onScopeDispose(stopChatButtonStateChanged)
onMounted(async () => {
  try {
    const state = await trayControls.getChatButtonState()
    chatFloatingShown.value = state.mode === 'floating' && state.floatingShown
  }
  catch (error) {
    console.warn('[TrayControlsTab] Failed to read the chat button state:', error)
  }
})

const statusKey = (name: string) => `tamagotchi.electron.tray.controls.status.${name}`
const tileLabelKey = (id: string) => `tamagotchi.electron.tray.controls.tiles.${id}`

function tileStatus(id: string): string {
  switch (id) {
    case 'mic':
      return t(statusKey(microphoneEnabled.value ? 'on' : 'off'))
    case 'voice':
      return t(statusKey(speechMuted.value ? 'off' : 'on'))
    case 'pin':
      return t(statusKey(alwaysOnTop.value ? 'pinned' : 'normal'))
    case 'fade':
      return t(statusKey(controlsIslandStore.fadeOnHoverEnabled ? 'on' : 'off'))
    case 'theme':
      return t(statusKey(themeMode.value === 'auto' ? 'system' : themeMode.value))
    case 'voice-fx':
      // Effect names are proper nouns, so no per-locale value keys are needed.
      return DAHLIA_VOICE_EFFECTS.find(effect => effect.id === voiceEffect.value)?.name ?? 'None'
    case 'dance':
      return t(statusKey(danceToMusic.value ? 'on' : 'off'))
    case 'motion':
      return t(statusKey(idleAnimations.value ? 'on' : 'off'))
    case 'stickers':
      return t(statusKey(desktopStickers.value ? 'on' : 'off'))
    case 'speech-bubble':
      return t(statusKey(speechBubble.value ? 'on' : 'off'))
    case 'mood':
      return t(statusKey(moodBubbles.value ? 'on' : 'off'))
    case 'chat-bubbles':
      return t(statusKey(chatBubbles.value ? 'on' : 'off'))
    case 'center':
      return t(statusKey('center'))
    case 'refresh':
      return t(statusKey('reload'))
    case 'quit':
      return t(statusKey('quit'))
    case 'chat':
    case 'hearing':
    case 'settings':
    default:
      return t(statusKey('open'))
  }
}

function tileActive(id: string): boolean {
  switch (id) {
    case 'mic':
      return microphoneEnabled.value
    case 'voice':
      return !speechMuted.value
    case 'chat':
      return chatFloatingShown.value
    case 'pin':
      return alwaysOnTop.value
    case 'fade':
      return controlsIslandStore.fadeOnHoverEnabled
    case 'voice-fx':
      return voiceEffect.value !== 'none'
    case 'dance':
      return danceToMusic.value
    case 'motion':
      return idleAnimations.value
    case 'stickers':
      return desktopStickers.value
    case 'speech-bubble':
      return speechBubble.value
    case 'mood':
      return moodBubbles.value
    case 'chat-bubbles':
      return chatBubbles.value
    default:
      return true
  }
}

/** True while the microphone button waits for the permission prompt. The tile is disabled, so a second press cannot start another request. */
const microphonePending = ref(false)

async function toggleMicrophone() {
  if (microphonePending.value)
    return
  if (microphoneEnabled.value) {
    microphoneEnabled.value = false
    return
  }

  microphonePending.value = true
  try {
    if (await settingsAudioDeviceStore.askPermission()) {
      microphoneEnabled.value = true
      return
    }
    // The tray popover hosts no dialog: a refusal opens Hearing settings instead.
    await trayControls.openSettings('/settings/modules/hearing')
  }
  catch (error) {
    console.error('[TrayControlsTab] Failed to toggle the microphone:', error)
  }
  finally {
    microphonePending.value = false
  }
}

function toggleAlwaysOnTop() {
  alwaysOnTop.value = !alwaysOnTop.value
  trayControls.setAlwaysOnTop(alwaysOnTop.value).catch((error: unknown) => {
    console.error('[TrayControlsTab] Failed to update always-on-top state:', error)
  })
}

function toggleFadeOnHover() {
  // The tray popover hosts no dialog: unlike the island menu, enabling here
  // skips the first-run fade notice.
  if (controlsIslandStore.fadeOnHoverEnabled)
    controlsIslandStore.disableFadeOnHover()
  else
    controlsIslandStore.enableFadeOnHover()
}

const voiceEffectOrder: DahliaVoiceEffect[] = ['none', 'soft', 'radio', 'echo', 'hall']

function cycleVoiceEffect() {
  const next = voiceEffectOrder[(voiceEffectOrder.indexOf(voiceEffect.value) + 1) % voiceEffectOrder.length]
  voiceEffect.value = next ?? 'none'
}

function handleTileClick(id: string) {
  switch (id) {
    case 'mic':
      void toggleMicrophone()
      break
    case 'voice':
      void toggleSpeechMuted()
      break
    case 'chat':
      trayControls.openChat().catch((error: unknown) => {
        console.error('[TrayControlsTab] Failed to open the chat:', error)
      })
      break
    case 'pin':
      toggleAlwaysOnTop()
      break
    case 'fade':
      toggleFadeOnHover()
      break
    case 'center':
      trayControls.centerMainWindow().catch((error: unknown) => {
        console.error('[TrayControlsTab] Failed to center the main window:', error)
      })
      break
    case 'hearing':
      trayControls.openSettings('/settings/modules/hearing').catch((error: unknown) => {
        console.error('[TrayControlsTab] Failed to open Hearing settings:', error)
      })
      break
    case 'settings':
      trayControls.openSettings('/settings').catch((error: unknown) => {
        console.error('[TrayControlsTab] Failed to open settings:', error)
      })
      break
    case 'theme':
      switchToNextTheme()
      break
    case 'refresh':
      window.location.reload()
      break
    case 'quit':
      trayControls.quitApp().catch((error: unknown) => {
        console.error('[TrayControlsTab] Failed to quit the app:', error)
      })
      break
    case 'voice-fx':
      cycleVoiceEffect()
      break
    case 'dance':
      danceToMusic.value = !danceToMusic.value
      break
    case 'motion':
      idleAnimations.value = !idleAnimations.value
      break
    case 'stickers':
      desktopStickers.value = !desktopStickers.value
      break
    case 'speech-bubble':
      speechBubble.value = !speechBubble.value
      break
    case 'mood':
      moodBubbles.value = !moodBubbles.value
      break
    case 'chat-bubbles':
      chatBubbles.value = !chatBubbles.value
      break
    default:
      console.warn(`[TrayControlsTab] Unknown control tile: ${id}`)
  }
}
</script>

<template>
  <div data-testid="tray-controls-tab" :class="['h-full flex flex-col space-y-2.5']">
    <!-- Header banner -->
    <div
      :class="[
        'flex items-center justify-between',
        'px-1 py-0.5',
      ]"
    >
      <div>
        <div class="flex items-center gap-1.5 text-xs text-neutral-800 font-bold dark:text-neutral-100">
          <div class="i-solar:widget-2-bold text-sm text-primary-500" />
          {{ t('tamagotchi.electron.tray.controls.title') }}
        </div>
        <div class="text-[10px] text-neutral-500 dark:text-neutral-400">
          {{ t('tamagotchi.electron.tray.controls.subtitle') }}
        </div>
      </div>
      <RouterLink
        :to="controlsCustomizerRoute"
        data-testid="tray-controls-customize"
        :class="[
          'px-2 py-1 rounded-lg text-[10px] font-semibold',
          'bg-neutral-100 dark:bg-neutral-800 hover:bg-neutral-200 dark:hover:bg-neutral-700',
          'text-neutral-700 dark:text-neutral-200 border border-neutral-200 dark:border-neutral-700',
          'transition flex items-center gap-1 cursor-pointer',
        ]"
      >
        <div class="i-solar:pen-new-square-linear text-xs" />
        {{ t('tamagotchi.electron.tray.controls.customize') }}
      </RouterLink>
    </div>

    <!-- Four-column, three-row responsive-density control grid (12 tiles total) -->
    <div
      :class="[
        'grid grid-cols-4 gap-2',
      ]"
    >
      <!-- Standard Tiles (11 tiles) -->
      <button
        v-for="tile in currentTiles"
        :key="tile.id"
        type="button"
        :data-testid="`tray-controls-tile-${tile.id}`"
        :aria-label="t(tileLabelKey(tile.id))"
        :title="tileStatus(tile.id)"
        :disabled="tile.id === 'mic' && microphonePending"
        :class="[
          'flex flex-col items-center justify-center cursor-pointer',
          'p-2 rounded-xl border transition group min-h-[84px] min-w-0',
          tileActive(tile.id)
            ? 'bg-white dark:bg-neutral-800 border-neutral-300 dark:border-neutral-700 shadow-sm'
            : 'bg-neutral-50/70 dark:bg-neutral-900/40 border-neutral-200/50 dark:border-neutral-800/50 opacity-70',
          tile.id === 'mic' && microphonePending ? 'opacity-50 pointer-events-none' : '',
        ]"
        @click="handleTileClick(tile.id)"
      >
        <div
          :class="[
            'w-9 h-9 rounded-lg flex items-center justify-center transition mb-1',
            tileActive(tile.id)
              ? 'text-primary-600 bg-primary-50 dark:bg-primary-950/40 dark:text-primary-400'
              : 'text-neutral-400 bg-neutral-200/50 dark:bg-neutral-800',
          ]"
        >
          <div :class="[tile.icon, 'text-lg']" />
        </div>
        <span class="w-full truncate text-center text-[10px] text-neutral-700 font-bold leading-tight dark:text-neutral-200">
          {{ t(tileLabelKey(tile.id)) }}
        </span>
        <span
          :class="[
            'text-[10px] font-mono leading-tight mt-1 truncate w-full text-center',
            tileActive(tile.id) ? 'text-primary-600 dark:text-primary-400 font-semibold' : 'text-neutral-400',
          ]"
        >
          {{ tileStatus(tile.id) }}
        </span>
      </button>

      <!-- 12th Tile: + Add Button (completes the 4-column x 3-row layout) -->
      <RouterLink
        :to="controlsCustomizerRoute"
        data-testid="tray-controls-add"
        :aria-label="t('tamagotchi.electron.tray.controls.add')"
        :class="[
          'flex flex-col items-center justify-center',
          'p-2 rounded-xl border border-dashed min-h-[84px] min-w-0',
          'border-neutral-300 dark:border-neutral-700 hover:border-primary-500',
          'bg-neutral-50/50 dark:bg-neutral-900/30 text-neutral-400 hover:text-primary-500',
          'transition group cursor-pointer',
        ]"
      >
        <div class="mb-1 h-7 w-7 flex items-center justify-center rounded-lg text-neutral-400 group-hover:text-primary-500">
          <div class="i-solar:add-circle-bold text-base" />
        </div>
        <span class="text-[10px] font-medium leading-tight">{{ t('tamagotchi.electron.tray.controls.add') }}</span>
        <span class="mt-0.5 text-[8px] text-neutral-400 leading-tight">+</span>
      </RouterLink>
    </div>

    <!-- Bottom Preset Bar -->
    <div
      :class="[
        'mt-auto p-2 rounded-xl',
        'bg-neutral-50 dark:bg-neutral-900/60',
        'border border-neutral-200/80 dark:border-neutral-800/80',
        'flex items-center justify-between text-xs',
      ]"
    >
      <div class="flex items-center gap-1.5">
        <div class="i-solar:layers-bold text-xs text-neutral-400" />
        <span class="text-[11px] text-neutral-600 font-medium dark:text-neutral-300">{{ t('tamagotchi.electron.tray.controls.preset') }}</span>
      </div>

      <!-- 3-Button Segmented Preset Switcher: Basic | Fun | Custom -->
      <div
        :class="[
          'flex items-center p-0.5 rounded-lg',
          'bg-neutral-200/70 dark:bg-neutral-800/80',
          'border border-neutral-200/60 dark:border-neutral-700/60',
        ]"
      >
        <button
          v-for="preset in (['Basic', 'Fun', 'Custom'] as const)"
          :key="preset"
          type="button"
          :data-testid="`tray-controls-preset-${preset}`"
          :class="[
            'px-2.5 py-0.5 rounded-md transition text-[10px] font-medium cursor-pointer',
            activePreset === preset
              ? 'bg-white dark:bg-neutral-700 text-primary-600 dark:text-primary-400 font-semibold shadow-xs'
              : 'text-neutral-500 hover:text-neutral-800 dark:text-neutral-400 dark:hover:text-neutral-200',
          ]"
          @click="activePreset = preset"
        >
          {{ t(`tamagotchi.electron.tray.controls.presets.${preset.toLowerCase()}`) }}
        </button>
      </div>
    </div>
  </div>
</template>
