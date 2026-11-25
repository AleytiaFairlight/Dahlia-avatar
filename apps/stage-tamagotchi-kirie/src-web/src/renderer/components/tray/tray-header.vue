<script setup lang="ts">
// Kirie tray header: the unified companion header for the tray popover.
// Mirrors the Electron tray header (unified layout, dynamic character avatar,
// settings shortcut, focus-mode collapse, accent palette hookup). Adaptations:
// - Avatar resolves from Dahlia's card and her VRM display-model preview image
//   through the shared Avatar component (no seed, so the fallback stays a
//   generic icon — never BeamAvatar).
// - Settings opens through the Kirie host bridge (Godot owns the window).
// - Collapse state persists under a Kirie-namespaced key and is exposed as a
//   v-model so the host can resize the window (see TrayWindowGeometry focus
//   helpers). No file from the Electron app is imported here.
// - Existing locale keys only. Strings without a key ('Accent Palette',
//   'Reset', the companion subtitle) are hardcoded until locale entries land.

import { useStopSpeakingButton } from '@proj-airi/stage-layouts/composables/useStopSpeakingButton'
import { ChatSessionsDrawer } from '@proj-airi/stage-ui/components'
import { getSpeechBusContext, speechOutputGetPlaybackState } from '@proj-airi/stage-ui/services/speech/bus'
import { useDisplayModelsStore } from '@proj-airi/stage-ui/stores/display-models'
import { useAiriCardStore } from '@proj-airi/stage-ui/stores/modules/airi-card'
import { useSettingsTheme } from '@proj-airi/stage-ui/stores/settings'
import { Avatar } from '@proj-airi/ui'
import { defineInvoke } from '@moeru/eventa'
import { useDark, useLocalStorage, useToggle } from '@vueuse/core'
import { storeToRefs } from 'pinia'
import { PopoverContent, PopoverPortal, PopoverRoot, PopoverTrigger } from 'reka-ui'
import { computed, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'

import { useHostSettings } from '../../host-context/settings'

withDefaults(defineProps<{
  /** Companion line under the name. Falls back to the default subtitle. */
  subtitle?: string
}>(), {
  subtitle: '',
})

const collapsedModel = defineModel<boolean | undefined>('collapsed')

const { t } = useI18n()

// Focus-mode collapse: persisted, and shared with the host through v-model.
const storedCollapsed = useLocalStorage('kirie:tray:is-collapsed', false)
const isCollapsed = computed<boolean>({
  get: () => collapsedModel.value ?? storedCollapsed.value,
  set: (value) => {
    collapsedModel.value = value
    storedCollapsed.value = value
  },
})

function toggleCollapse() {
  isCollapsed.value = !isCollapsed.value
}

// Dynamic Dahlia avatar: the active card name plus the preview image of her
// selected VRM display model. No seed is passed, so the fallback stays a
// generic icon (never BeamAvatar).
const airiCardStore = useAiriCardStore()
const { activeCard } = storeToRefs(airiCardStore)
const displayModelsStore = useDisplayModelsStore()

const characterName = computed(() => activeCard.value?.name || 'Dahlia')

const avatarSrc = shallowRef<string | null>(null)
watch(() => airiCardStore.selectedAvatarModel?.displayModelId, async (displayModelId) => {
  avatarSrc.value = null
  if (!displayModelId)
    return
  try {
    avatarSrc.value = (await displayModelsStore.getDisplayModel(displayModelId))?.previewImage ?? null
  }
  catch {
    avatarSrc.value = null
  }
}, { immediate: true })

// Character / session switcher.
const sessionsDrawerOpen = shallowRef(false)

// Settings shortcut: routes to the Kirie settings window.
const hostSettings = useHostSettings()

function handleOpenSettings() {
  void hostSettings.open().catch((error: unknown) => {
    console.warn('[tray-header] Failed to open settings:', error)
  })
}

// Rapid action pills: voice mute follows the chat header mute button wiring
// (the mute request may target the renderer that owns playback).
const getOutputPlaybackState = defineInvoke(getSpeechBusContext(), speechOutputGetPlaybackState)
const { speechMuted, toggleSpeechMuted } = useStopSpeakingButton({
  resolveSpeakingState: async () => {
    const state = await getOutputPlaybackState(undefined, {
      signal: AbortSignal.timeout(1000),
    })
    return state.speaking
  },
})

// Theme toggle.
const isDark = useDark({ disableTransition: false })
const toggleDark = useToggle(isDark)

// Accent palette picker (same swatches and store hookup as the settings theme header).
const settingsTheme = useSettingsTheme()
const colorSpectrumRows = [
  [
    { name: 'Crimson', color: '#E11D48' },
    { name: 'Coral', color: '#F43F5E' },
    { name: 'Tangerine', color: '#EA580C' },
    { name: 'Marigold', color: '#F59E0B' },
    { name: 'Amber', color: '#EAB308' },
    { name: 'Lemon', color: '#84CC16' },
  ],
  [
    { name: 'Lime', color: '#65A30D' },
    { name: 'Emerald', color: '#16A34A' },
    { name: 'Mint', color: '#10B981' },
    { name: 'Jade', color: '#059669' },
    { name: 'Viridian', color: '#0D9488' },
    { name: 'Teal', color: '#0891B2' },
  ],
  [
    { name: 'Turquoise', color: '#06B6D4' },
    { name: 'Cyan', color: undefined },
    { name: 'Cerulean', color: '#2563EB' },
    { name: 'Cobalt', color: '#3B82F6' },
    { name: 'Sapphire', color: '#4F46E5' },
    { name: 'Denim', color: '#6366F1' },
  ],
  [
    { name: 'Indigo', color: '#7C3AED' },
    { name: 'Amethyst', color: '#9333EA' },
    { name: 'Violet', color: '#A855F7' },
    { name: 'Fuchsia', color: '#C026D3' },
    { name: 'Magenta', color: '#DB2777' },
    { name: 'Rose', color: '#E11D74' },
  ],
]

// Locale entries for these strings do not exist yet (no locale-yaml edits on
// this task); they stay hardcoded until then.
// Requested keys: `tamagotchi.stage.tray.header.subtitle`,
// `tamagotchi.stage.tray.header.accent-palette`, `tamagotchi.stage.tray.header.reset`.
const displaySubtitle = computed(() => {
  return 'Ready to chat with you!'
})
</script>

<template>
  <div
    data-testid="kirie-tray-header"
    :class="[
      'flex justify-between gap-2 flex-shrink-0',
      isCollapsed
        ? 'px-3.5 py-1.5 min-h-[35px] items-center'
        : 'px-3.5 pt-2.5 pb-1.5 items-start',
    ]"
  >
    <!-- Left: Expanded Identity -->
    <div v-if="!isCollapsed" class="min-w-0 flex items-center gap-2.5 pt-0.5">
      <div
        :class="[
          'relative w-18 h-18 rounded-full overflow-hidden flex-shrink-0',
          'border-2 border-primary-500/70 shadow-sm',
          'bg-neutral-100 dark:bg-neutral-800',
        ]"
      >
        <Avatar :src="avatarSrc" :alt="characterName" class="h-full w-full" />
      </div>

      <div class="min-w-0 flex-1">
        <button
          type="button"
          :title="t('stage.chat.sessions.title')"
          :class="[
            'flex items-center gap-1.5 cursor-pointer select-none text-left rounded-lg p-0.5 -ml-1 transition max-w-full',
            'hover:bg-neutral-100/80 dark:hover:bg-neutral-800/80',
          ]"
          @click="sessionsDrawerOpen = true"
        >
          <span class="truncate text-base text-primary-600 font-bold tracking-tight dark:text-primary-400">
            {{ characterName }}
          </span>
          <div
            :class="[
              'p-0.5 px-1 rounded-md transition flex items-center justify-center flex-shrink-0',
              'bg-neutral-100/90 hover:bg-neutral-200/80 dark:bg-neutral-800/90 dark:hover:bg-neutral-700/80',
              'border border-neutral-200/70 dark:border-neutral-700/70 shadow-xs',
              'text-neutral-500 dark:text-neutral-400',
            ]"
          >
            <div class="i-solar:alt-arrow-down-linear text-xs" />
          </div>
        </button>
        <div class="mt-0.5 text-xs text-neutral-500 leading-tight italic dark:text-neutral-400">
          {{ subtitle || displaySubtitle }}
        </div>
      </div>
    </div>

    <!-- Left: Collapsed Compact Identity -->
    <div v-else class="min-w-0 flex flex-1 items-center">
      <button
        type="button"
        :title="t('stage.chat.sessions.title')"
        :class="[
          'flex items-center gap-2 cursor-pointer select-none text-left rounded-lg px-1 py-0.5 -ml-1 transition max-w-full',
          'hover:bg-neutral-100/80 dark:hover:bg-neutral-800/80',
        ]"
        @click="sessionsDrawerOpen = true"
      >
        <div class="shadow-xs relative h-6 w-6 flex-shrink-0 overflow-hidden border border-primary-500/70 rounded-full">
          <Avatar :src="avatarSrc" :alt="characterName" class="h-full w-full" />
        </div>
        <span class="truncate text-xs text-primary-600 font-bold tracking-tight dark:text-primary-400">
          {{ characterName }}
        </span>
        <div class="i-solar:alt-arrow-down-linear flex-shrink-0 text-[10px] text-neutral-400" />
      </button>
    </div>

    <!-- Right: Window Controls + Rapid Action Pills (when expanded) -->
    <div class="flex flex-shrink-0 flex-col items-end gap-1.5">
      <!-- Top-Right: [Collapse Chevron] [Settings] -->
      <div class="flex items-center gap-1 -mr-1">
        <!-- Chevron collapse/expand button -->
        <button
          type="button"
          data-testid="kirie-tray-header-collapse"
          :title="isCollapsed ? t('tamagotchi.stage.controls-island.expand') : t('tamagotchi.stage.controls-island.collapse')"
          :aria-expanded="!isCollapsed"
          :class="[
            'p-1 rounded-md transition cursor-pointer',
            isCollapsed
              ? 'text-primary-500 bg-primary-50 dark:bg-primary-950/60'
              : 'text-neutral-400 hover:text-neutral-700 dark:hover:text-neutral-200',
          ]"
          @click="toggleCollapse"
        >
          <div :class="[isCollapsed ? 'i-solar:alt-arrow-down-linear' : 'i-solar:alt-arrow-up-linear', 'text-xs']" />
        </button>

        <!-- Settings shortcut: routes to the Kirie settings window -->
        <button
          type="button"
          data-testid="kirie-tray-header-settings"
          :title="t('tamagotchi.stage.controls-island.open-settings')"
          class="cursor-pointer rounded-md p-1 text-neutral-400 transition hover:text-neutral-700 dark:hover:text-neutral-200"
          @click="handleOpenSettings"
        >
          <div class="i-solar:settings-linear text-xs" />
        </button>
      </div>

      <!-- Rapid Actions Row: Voice Mute | Theme | Accent Palette (Expanded only) -->
      <div v-show="!isCollapsed" class="flex flex-shrink-0 items-center gap-1.5">
        <div
          :class="[
            'flex items-center gap-1 p-0.5 rounded-full flex-shrink-0',
            'bg-neutral-100/80 dark:bg-neutral-800/80',
            'border border-neutral-200/60 dark:border-neutral-700/60',
          ]"
        >
          <!-- Rapid Pill: Voice Mute -->
          <button
            type="button"
            :title="speechMuted ? t('stage.speech-output.unmute') : t('stage.speech-output.mute')"
            :aria-pressed="speechMuted"
            :class="[
              'p-1.5 rounded-full transition cursor-pointer',
              !speechMuted
                ? 'bg-primary-50 text-primary-600 dark:bg-primary-950/60 dark:text-primary-400'
                : 'bg-neutral-100 text-neutral-400 dark:bg-neutral-800 dark:text-neutral-500 hover:text-neutral-600',
            ]"
            @click="toggleSpeechMuted"
          >
            <div :class="[!speechMuted ? 'i-solar:volume-loud-bold' : 'i-solar:volume-cross-bold', 'text-xs']" />
          </button>

          <!-- Rapid Pill: Theme Toggle (Moon / Sun) -->
          <button
            type="button"
            :title="isDark ? t('tamagotchi.stage.controls-island.switch-to-light-mode') : t('tamagotchi.stage.controls-island.switch-to-dark-mode')"
            :class="[
              'p-1.5 rounded-full transition cursor-pointer',
              isDark
                ? 'bg-primary-50 text-primary-600 dark:bg-primary-950/60 dark:text-primary-400'
                : 'bg-neutral-100 text-neutral-400 dark:bg-neutral-800 dark:text-neutral-500 hover:text-neutral-600',
            ]"
            @click="toggleDark()"
          >
            <div :class="[isDark ? 'i-solar:moon-bold' : 'i-solar:sun-2-bold', 'text-xs']" />
          </button>

          <!-- Rapid Pill: Accent Palette Picker -->
          <PopoverRoot>
            <PopoverTrigger as-child>
              <button
                type="button"
                title="Accent Palette"
                class="group flex cursor-pointer items-center justify-center rounded-full p-1 transition hover:bg-neutral-200/70 dark:hover:bg-neutral-700/70"
              >
                <div class="shadow-xs h-3.5 w-3.5 rounded-full bg-primary-500 ring-1 ring-black/15 transition-transform group-hover:scale-110 dark:ring-white/25" />
              </button>
            </PopoverTrigger>
            <PopoverPortal>
              <PopoverContent
                side="bottom"
                align="end"
                :side-offset="8"
                :collision-padding="10"
                :class="[
                  'z-[10050] max-w-[260px] w-auto p-3 rounded-2xl',
                  'bg-white/95 dark:bg-neutral-900/95 backdrop-blur-xl shadow-2xl',
                  'border border-neutral-200/90 dark:border-neutral-800/90',
                ]"
              >
                <div class="mb-2.5 flex items-center justify-between border-b border-neutral-100 pb-2 dark:border-neutral-800">
                  <div class="flex items-center gap-1.5">
                    <div class="i-solar:palette-round-bold-duotone text-xs text-primary-500" />
                    <span class="text-xs text-neutral-800 font-semibold dark:text-neutral-200">
                      Accent Palette
                    </span>
                  </div>
                  <button
                    type="button"
                    :class="[
                      'flex items-center gap-1 px-2 py-0.5 rounded-lg text-[11px] font-medium transition-all cursor-pointer',
                      'border border-amber-500/40 text-amber-600 dark:border-amber-400/40 dark:text-amber-400',
                      'hover:bg-amber-500/10 active:scale-95',
                    ]"
                    @click="settingsTheme.setThemeColorsHue()"
                  >
                    <div class="i-solar:restart-linear text-[10px]" />
                    <span>Reset</span>
                  </button>
                </div>

                <div class="flex flex-col gap-1.5">
                  <div
                    v-for="(row, rowIdx) in colorSpectrumRows"
                    :key="rowIdx"
                    class="grid grid-cols-6 gap-1.5"
                  >
                    <button
                      v-for="swatch in row"
                      :key="swatch.name"
                      type="button"
                      :title="swatch.name"
                      :class="[
                        'relative h-6 w-6 rounded-md transition-all duration-150 cursor-pointer',
                        'hover:scale-115 hover:z-10 hover:shadow-md focus:outline-none',
                        settingsTheme.isColorSelectedForPrimary(swatch.color)
                          ? 'ring-2 ring-primary-500 ring-offset-1 dark:ring-offset-neutral-900 scale-105 z-5 shadow-xs'
                          : 'ring-1 ring-black/10 dark:ring-white/10',
                      ]"
                      :style="{
                        backgroundColor: swatch.color || 'oklch(65% 0.18 220.44)',
                      }"
                      @click="settingsTheme.applyPrimaryColorFrom(swatch.color)"
                    >
                      <div
                        v-if="settingsTheme.isColorSelectedForPrimary(swatch.color)"
                        class="shadow-xs absolute inset-0 m-auto h-1.5 w-1.5 rounded-full bg-white"
                      />
                    </button>
                  </div>
                </div>
              </PopoverContent>
            </PopoverPortal>
          </PopoverRoot>
        </div>
      </div>
    </div>
  </div>

  <ChatSessionsDrawer v-model="sessionsDrawerOpen" />
</template>
