<script setup lang="ts">
// Tray companion shell: the popover by the tray icon. Composes the sibling
// tray pieces (header, chat tab, controls tab, status tab) with the tab
// switcher and the host-owned pin/close/collapse wiring.

import { useLocalStorage } from '@vueuse/core'
import { defineAsyncComponent, onMounted, ref, watch } from 'vue'

import { useHostTrayPopover } from '../../host-context/tray'

import TrayHeader from './tray-header.vue'

defineOptions({ name: 'TrayCompanionShell' })

// Asynchronous tabs for a minimal initial memory footprint.
const TrayChatTab = defineAsyncComponent(() => import('./tray-chat-tab.vue'))
const TrayControlsTab = defineAsyncComponent(() => import('./TrayControlsTab.vue'))
const TrayStatusTab = defineAsyncComponent(() => import('./TrayStatusTab.vue'))

// Tab state persistence: remembers the last opened tab, like the Electron tray page.
const activeTab = useLocalStorage<'chat' | 'controls' | 'status'>('dahlia:tray:active-tab', 'controls')

const popover = useHostTrayPopover()

// The header owns the persisted collapse flag through this model; the shell
// mirrors it to the host so the manager can resize the popover window.
// Starts unset so the header's persisted flag wins until the user toggles.
const isCollapsed = ref<boolean | undefined>(undefined)

const isPinned = ref(false)

onMounted(async () => {
  try {
    isPinned.value = await popover.getPinState()
  }
  catch {
    // Falls back to unpinned when running outside the host context.
  }
  try {
    await popover.setCollapsed(isCollapsed.value ?? false)
  }
  catch (error) {
    console.warn('[tray-companion-shell] Failed to sync the collapse state:', error)
  }
})

watch(isCollapsed, async (collapsed) => {
  try {
    await popover.setCollapsed(collapsed ?? false)
  }
  catch (error) {
    console.warn('[tray-companion-shell] Failed to sync the collapse state:', error)
  }
})

async function handleTogglePin() {
  try {
    isPinned.value = await popover.togglePin(!isPinned.value)
  }
  catch {
    isPinned.value = !isPinned.value
  }
}

async function handleClose() {
  try {
    await popover.close()
  }
  catch (error) {
    console.warn('[tray-companion-shell] Failed to close the shell:', error)
  }
}

const windowButtonClass = [
  'p-1 rounded-md transition cursor-pointer',
  'text-neutral-400 hover:text-neutral-700 dark:hover:text-neutral-200',
]
</script>

<template>
  <div
    data-testid="tray-companion-shell"
    :class="[
      'w-full h-full p-2 select-none',
      'flex flex-col relative bg-transparent',
    ]"
  >
    <!-- Speech-bubble pointer / caret notch (points up to the tray icon) -->
    <div
      :class="[
        'w-3.5 h-3.5 rotate-45 mx-auto -mb-2 z-20',
        'bg-white dark:bg-neutral-900',
        'border-t border-l border-neutral-200/90 dark:border-neutral-800/90 shadow-sm',
      ]"
    />

    <!-- Main card body container -->
    <div
      :class="[
        'flex-1 flex flex-col overflow-hidden',
        'bg-white/95 dark:bg-neutral-900/95 backdrop-blur-xl',
        'border border-neutral-200/90 dark:border-neutral-800/90',
        'rounded-2xl shadow-xl z-10',
      ]"
    >
      <!-- 1. COMPANION HEADER (avatar, settings, collapse, rapid pills) -->
      <TrayHeader v-model:collapsed="isCollapsed" />

      <!-- 2. SEGMENTED TAB SWITCHER with pin + close -->
      <div
        v-show="!isCollapsed"
        :class="[
          'px-2 pb-1.5 flex-shrink-0 flex items-center gap-1',
          'bg-neutral-50/50 dark:bg-neutral-950/30',
        ]"
      >
        <div
          role="tablist"
          :class="[
            'flex-1 grid grid-cols-3 gap-1 p-1 rounded-xl',
            'bg-neutral-100 dark:bg-neutral-800/80',
            'text-sm font-semibold',
          ]"
        >
          <button
            v-for="tab in (['chat', 'controls', 'status'] as const)"
            :key="tab"
            type="button"
            role="tab"
            :data-testid="`tray-companion-shell-tab-${tab}`"
            :aria-selected="activeTab === tab"
            :class="[
              'py-1 rounded-lg transition flex items-center justify-center gap-1.5 capitalize',
              activeTab === tab
                ? 'bg-white dark:bg-neutral-700 text-primary-600 dark:text-primary-400 shadow-sm'
                : 'text-neutral-500 dark:text-neutral-400 hover:text-neutral-800 dark:hover:text-neutral-200',
            ]"
            @click="activeTab = tab"
          >
            <div
              :class="[
                tab === 'chat' ? 'i-solar:chat-round-line-bold'
                : tab === 'controls' ? 'i-solar:widget-2-bold'
                  : 'i-solar:chart-square-bold',
                'text-xs',
              ]"
            />
            {{ tab }}
          </button>
        </div>

        <!-- Pin button -->
        <button
          type="button"
          data-testid="tray-companion-shell-pin"
          title="Pin window"
          :aria-pressed="isPinned"
          :class="[
            windowButtonClass,
            isPinned && 'text-primary-500 bg-primary-50 dark:bg-primary-950/60',
          ]"
          @click="handleTogglePin"
        >
          <div class="i-solar:pin-bold text-xs" />
        </button>

        <!-- Close button -->
        <button
          type="button"
          data-testid="tray-companion-shell-close"
          title="Close"
          :class="[windowButtonClass]"
          @click="handleClose"
        >
          <div class="i-solar:close-square-linear text-xs" />
        </button>
      </div>

      <!-- 3. TAB CONTENT BODY (Scrollable with KeepAlive) -->
      <div class="min-h-0 flex-1 overflow-y-auto p-3">
        <KeepAlive>
          <TrayStatusTab v-if="activeTab === 'status'" />
          <TrayChatTab v-else-if="activeTab === 'chat'" />
          <TrayControlsTab v-else />
        </KeepAlive>
      </div>
    </div>
  </div>
</template>
