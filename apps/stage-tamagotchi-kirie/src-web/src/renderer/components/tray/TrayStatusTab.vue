<script setup lang="ts">
import { useIntervalFn } from '@vueuse/core'
import { computed, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'

// The tray owner re-exports `useHostTrayStatus` from the host-context index
// when it wires the tabs up; until then the tab imports it by relative path
// so no other agent's file changes.
import { useHostTrayStatus } from '../../host-context/tray-status'

import TrayStatusMeter from './TrayStatusMeter.vue'
import { formatDisplaySize, formatIdleDuration, formatPlatformName, formatShare } from './tray-status-format'

const { t } = useI18n()
const status = useHostTrayStatus()
const refreshing = shallowRef(false)

/** Renderer-local reading like the Electron tab (no host source needed). */
const appRamMb = shallowRef<number | null>(readAppRamMb())
useIntervalFn(() => {
  appRamMb.value = readAppRamMb()
}, 5000)

function readAppRamMb(): number | null {
  const heap = (window.performance as { memory?: { usedJSHeapSize?: number } } | undefined)?.memory?.usedJSHeapSize
  if (typeof heap !== 'number' || !Number.isFinite(heap))
    return null
  return Math.round(heap / (1024 * 1024))
}

/** Renderer-local capability probe like the Electron tab: WebGPU when exposed, else WebGL. */
const gpuEngine = (typeof navigator !== 'undefined' && 'gpu' in navigator && Boolean(navigator.gpu)) ? 'WebGPU' : 'WebGL'
const gpuLabel = computed(() => `${t('tamagotchi.electron.tray.status.rows.gpu')} (${gpuEngine})`)

const appRamText = computed(() => appRamMb.value == null ? null : `${appRamMb.value} MB`)

const cpuText = computed(() => formatShare(status.pcState.value?.cpu))
const memoryText = computed(() => formatShare(status.pcState.value?.memory))
const gpuText = computed(() => formatShare(status.pcState.value?.gpu))
const cpuBar = computed(() => barValue(status.pcState.value?.cpu))
const memoryBar = computed(() => barValue(status.pcState.value?.memory))
const gpuBar = computed(() => barValue(status.pcState.value?.gpu))

const idleText = computed(() => formatIdleDuration(status.pcState.value?.idleSeconds))

const foregroundText = computed(() => {
  const app = status.pcState.value?.app?.trim()
  const title = status.pcState.value?.title?.trim()
  if (app && title)
    return `${app} — ${title}`
  return app || title || null
})

const platformText = computed(() => formatPlatformName(status.platform.value))

const displayText = computed(() => {
  const snapshot = status.display.value
  if (!snapshot)
    return null
  return formatDisplaySize(snapshot.bounds.width, snapshot.bounds.height, snapshot.scale)
})

const updatedText = computed(() => {
  if (status.updatedAt.value == null)
    return null
  const seconds = Math.max(0, Math.round((Date.now() - status.updatedAt.value) / 1000))
  return t('tamagotchi.electron.tray.status.updated-seconds-ago', { seconds })
})

function barValue(value: unknown): number | null {
  if (typeof value !== 'number' || !Number.isFinite(value))
    return null
  return Math.min(100, Math.max(0, value))
}

async function handleRefresh() {
  if (refreshing.value)
    return
  refreshing.value = true
  try {
    await status.refresh()
  }
  finally {
    refreshing.value = false
  }
}
</script>

<template>
  <section class="tray-status-tab flex flex-col gap-4 p-4" :aria-label="t('tamagotchi.electron.tray.status.title')">
    <header class="flex items-center justify-between gap-2">
      <h2 class="text-base font-semibold">
        {{ t('tamagotchi.electron.tray.status.title') }}
      </h2>
      <button
        type="button"
        class="rounded-full px-3 py-1 text-sm shadow-sm transition-opacity hover:opacity-80 disabled:opacity-50"
        :disabled="refreshing"
        @click="handleRefresh"
      >
        {{ t('tamagotchi.electron.tray.status.refresh') }}
      </button>
    </header>

    <p v-if="status.isLoading.value" class="text-sm opacity-70">
      {{ t('tamagotchi.electron.tray.status.loading') }}
    </p>
    <p v-else-if="status.lastError.value && !status.pcState.value" class="text-sm opacity-70">
      {{ t('tamagotchi.electron.tray.status.error') }}
    </p>
    <template v-else>
      <div>
        <h3 class="mb-2 text-sm font-medium opacity-70">
          {{ t('tamagotchi.electron.tray.status.sections.runtime') }}
        </h3>
        <dl class="flex flex-col gap-2">
          <TrayStatusMeter :label="t('tamagotchi.electron.tray.status.rows.cpu')" :text="cpuText" :bar="cpuBar" />
          <TrayStatusMeter :label="t('tamagotchi.electron.tray.status.rows.memory')" :text="memoryText" :bar="memoryBar" />
          <TrayStatusMeter :label="gpuLabel" :text="gpuText" :bar="gpuBar" />
          <div class="flex items-baseline justify-between gap-2 text-sm">
            <dt class="opacity-70">
              {{ t('tamagotchi.electron.tray.status.rows.app-ram') }}
            </dt>
            <dd>{{ appRamText ?? t('tamagotchi.electron.tray.status.unavailable') }}</dd>
          </div>
          <div class="flex items-baseline justify-between gap-2 text-sm">
            <dt class="opacity-70">
              {{ t('tamagotchi.electron.tray.status.rows.idle') }}
            </dt>
            <dd>{{ idleText ?? t('tamagotchi.electron.tray.status.unavailable') }}</dd>
          </div>
          <div class="flex items-baseline justify-between gap-2 text-sm">
            <dt class="opacity-70">
              {{ t('tamagotchi.electron.tray.status.rows.foreground-app') }}
            </dt>
            <dd class="truncate text-right">
              {{ foregroundText ?? t('tamagotchi.electron.tray.status.unavailable') }}
            </dd>
          </div>
        </dl>
      </div>

      <div>
        <h3 class="mb-2 text-sm font-medium opacity-70">
          {{ t('tamagotchi.electron.tray.status.sections.hardware') }}
        </h3>
        <dl class="flex flex-col gap-2 text-sm">
          <div class="flex items-baseline justify-between gap-2">
            <dt class="opacity-70">
              {{ t('tamagotchi.electron.tray.status.rows.host-name') }}
            </dt>
            <dd class="truncate text-right">
              {{ status.hostName.value ?? t('tamagotchi.electron.tray.status.unavailable') }}
            </dd>
          </div>
          <div class="flex items-baseline justify-between gap-2">
            <dt class="opacity-70">
              {{ t('tamagotchi.electron.tray.status.rows.platform') }}
            </dt>
            <dd>{{ platformText ?? t('tamagotchi.electron.tray.status.unavailable') }}</dd>
          </div>
          <div class="flex items-baseline justify-between gap-2">
            <dt class="opacity-70">
              {{ t('tamagotchi.electron.tray.status.rows.display') }}
            </dt>
            <dd>{{ displayText ?? t('tamagotchi.electron.tray.status.unavailable') }}</dd>
          </div>
          <div class="flex items-baseline justify-between gap-2">
            <dt class="opacity-70">
              {{ t('tamagotchi.electron.tray.status.rows.app-version') }}
            </dt>
            <dd>{{ status.appVersion.value ?? t('tamagotchi.electron.tray.status.unavailable') }}</dd>
          </div>
        </dl>
      </div>

      <p v-if="updatedText" class="text-xs opacity-50">
        {{ updatedText }}
      </p>
    </template>
  </section>
</template>
