// Dahlia: tray status tab, ported from dasilva333/airi bb50fd009 (runtime metrics, hardware stats dashboard).
// Fed from Dahlia's own sources: the chat session store + IndexedDB chatSessionsRepo for token usage, the
// consciousness store for the model, the speech/vision/stage-model stores for service states, Dahlia's screen
// watcher status (dahlia/screen-watch-status) and PC awareness switch (dahlia/pc-awareness) for capture state,
// and the main process PC state (dahlia:pc-state: cpu/memory/gpu load) for hardware stats. Omitted from the
// upstream original: the AIRI analytics/token endpoints (live-session voice tokens, System-1 cloud tokens —
// no such stores or account exist in this fork) and the "Generate Report" customizer RPC (no customizer
// window or electronCustomizerToggleVisibility in this fork). No BeamAvatar, Live2D, or sign-in code.
// This file is Dahlia's (tray/StatusTab.vue has no upstream counterpart wired to these sources).

<script setup lang="ts">
import { chatSessionsRepo } from '@proj-airi/stage-ui/database/repos/chat-sessions.repo'
import { useSpeakingStore } from '@proj-airi/stage-ui/stores/audio'
import { useChatSessionStore } from '@proj-airi/stage-ui/stores/chat/session-store'
import { useChatStreamStore } from '@proj-airi/stage-ui/stores/chat/stream-store'
import { useDahliaChatIdentity } from '@proj-airi/stage-ui/stores/dahlia-chat-sync'
import { useConsciousnessStore } from '@proj-airi/stage-ui/stores/modules/consciousness'
import { useSpeechStore } from '@proj-airi/stage-ui/stores/modules/speech'
import { useVisionStore } from '@proj-airi/stage-ui/stores/modules/vision'
import { useSettingsStageModel } from '@proj-airi/stage-ui/stores/settings/stage-model'
import { onClickOutside, useIntervalFn, useLocalStorage } from '@vueuse/core'
import { storeToRefs } from 'pinia'
import { computed, ref, useTemplateRef, watch } from 'vue'

const consciousnessStore = useConsciousnessStore()
const chatSessionStore = useChatSessionStore()
const chatStreamStore = useChatStreamStore()
const speechStore = useSpeechStore()
const speakingStore = useSpeakingStore()
const visionStore = useVisionStore()
const stageModelStore = useSettingsStageModel()
const { userId } = useDahliaChatIdentity()

const isSpeaking = computed(() => Boolean(speakingStore.nowSpeaking))

// Local token estimate (upstream @proj-airi/stage-shared estimateTokens, absent from this fork's
// stage-shared: CJK characters tokenize roughly 1:1, other text at ~4 chars per token).
function estimateTokens(text: string): number {
  const trimmed = text.trim()
  if (!trimmed)
    return 1

  let cjkCount = 0
  for (const char of trimmed) {
    const cp = char.codePointAt(0) ?? 0
    if (
      (cp >= 0x4E00 && cp <= 0x9FFF) // CJK Unified Ideographs
      || (cp >= 0x3400 && cp <= 0x4DBF) // CJK Ext-A
      || (cp >= 0x20000 && cp <= 0x2A6DF) // CJK Ext-B
      || (cp >= 0xF900 && cp <= 0xFAFF) // CJK Compatibility Ideographs
      || (cp >= 0x3000 && cp <= 0x303F) // CJK Symbols and Punctuation
      || (cp >= 0x3040 && cp <= 0x309F) // Hiragana
      || (cp >= 0x30A0 && cp <= 0x30FF) // Katakana
      || (cp >= 0xAC00 && cp <= 0xD7AF) // Hangul Syllables
    ) {
      cjkCount++
    }
  }

  const nonCjkCount = trimmed.length - cjkCount
  return Math.max(1, cjkCount + Math.ceil(nonCjkCount / 4))
}

function messageTokens(content: unknown): number {
  if (typeof content === 'string')
    return estimateTokens(content)
  if (Array.isArray(content)) {
    const textOnly = content
      .map((part: unknown) => {
        if (typeof part === 'string')
          return part
        if (typeof part === 'object' && part !== null && 'text' in part && typeof part.text === 'string')
          return part.text
        return ''
      })
      .join('')
    return estimateTokens(textOnly)
  }
  return 0
}

// Hardware stats from Dahlia's main process PC state (dahlia-pc-state.ts: cpu/memory/gpu load,
// 0-100; first cpu sample is undefined until measured twice). Nothing is collected until asked.
interface DahliaPcLoad {
  cpu?: number
  memory?: number
  gpu?: number
}
interface DahliaIpcRenderer {
  invoke: (...args: [channel: string, ...args: unknown[]]) => Promise<unknown>
}
interface DahliaElectronApi {
  ipcRenderer?: DahliaIpcRenderer
}
interface DahliaElectronWindow {
  electron?: DahliaElectronApi
}
interface DahliaPcStateResponse {
  cpu?: unknown
  memory?: unknown
  gpu?: unknown
}
interface PerformanceWithMemory extends Performance {
  memory?: {
    usedJSHeapSize?: number
  }
}
const pcLoad = ref<DahliaPcLoad>({})
function loadPercent(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value)
    ? Math.round(Math.min(100, Math.max(0, value)))
    : undefined
}
async function updatePcLoad() {
  try {
    const electronWindow = window as unknown as DahliaElectronWindow | undefined
    const invoke = electronWindow?.electron?.ipcRenderer?.invoke
    if (typeof invoke !== 'function')
      return
    const state = await invoke.call(electronWindow?.electron?.ipcRenderer, 'dahlia:pc-state') as DahliaPcStateResponse | null | undefined
    if (state && typeof state === 'object') {
      pcLoad.value = {
        cpu: loadPercent(state.cpu),
        memory: loadPercent(state.memory),
        gpu: loadPercent(state.gpu),
      }
    }
  }
  catch {
    // Browser preview or main process unavailable: rows fall back to '—'.
  }
}

// RAM & GPU Metrics
const appRamMb = ref(0)
function updateRam() {
  const usedHeap = typeof window === 'undefined'
    ? undefined
    : (window.performance as PerformanceWithMemory | undefined)?.memory?.usedJSHeapSize
  if (typeof usedHeap === 'number') {
    appRamMb.value = Math.round(usedHeap / (1024 * 1024))
  }
  else {
    appRamMb.value = 148
  }
}
updateRam()
void updatePcLoad()
useIntervalFn(updateRam, 5000)
useIntervalFn(updatePcLoad, 5000)

function formatLoad(value: number | undefined): string {
  return value == null ? '—' : `${value} %`
}

const gpuEngineLabel = computed(() => {
  if (typeof navigator !== 'undefined' && 'gpu' in navigator && Boolean(navigator.gpu))
    return 'WebGPU'
  return 'WebGL'
})

// Dahlia's screen watcher writes its state here (dahlia-screen-watch.ts); PC awareness writes its
// switch + status under dahlia/pc-awareness(-status) (libs/dahlia-pc-awareness.ts).
const screenWatchRaw = useLocalStorage('dahlia/screen-watch-status', '')
const pcAwarenessSwitch = useLocalStorage('dahlia/pc-awareness', '')
const isScreenWatching = computed(() => {
  try {
    const parsed = JSON.parse(screenWatchRaw.value || 'null') as { running?: boolean } | null
    return parsed?.running === true
  }
  catch {
    return false
  }
})

// Stage Renderer status (no control-strip/stage-mate store in this fork; the stage-model renderer
// plus speaking/streaming activity drive Idle vs Active).
const { activeModel, providerModels } = storeToRefs(consciousnessStore)
const { messages } = storeToRefs(chatSessionStore)
const { streamingMessage, activeTurns } = storeToRefs(chatStreamStore)

const isBusy = computed(() => {
  if (isSpeaking.value)
    return true
  const streaming = streamingMessage.value as { content?: unknown } | undefined
  if (typeof streaming?.content === 'string' ? streaming.content.length > 0 : Boolean(streaming?.content))
    return true
  return (activeTurns.value?.length ?? 0) > 0
})

const stageRendererStatus = computed(() => {
  const renderer = stageModelStore.stageModelRenderer
  if (!renderer || renderer === 'disabled') {
    return {
      label: 'Off',
      colorClass: 'bg-neutral-400 dark:bg-neutral-600',
      textClass: 'text-neutral-500 dark:text-neutral-400',
      pulse: false,
    }
  }
  if (isBusy.value) {
    return {
      label: 'Active',
      colorClass: 'bg-emerald-500',
      textClass: 'text-emerald-600 dark:text-emerald-400',
      pulse: true,
    }
  }
  return {
    label: 'Idle',
    colorClass: 'bg-emerald-500',
    textClass: 'text-emerald-600 dark:text-emerald-400',
    pulse: false,
  }
})

// Voice / TTS status (no voice mute key in this fork, so no Muted state).
const voiceTtsStatus = computed(() => {
  if (!speechStore.configured) {
    return {
      label: 'Not Configured',
      colorClass: 'bg-neutral-400 dark:bg-neutral-600',
      textClass: 'text-neutral-500 dark:text-neutral-400',
      pulse: false,
    }
  }
  if (isSpeaking.value) {
    return {
      label: 'Speaking',
      colorClass: 'bg-emerald-400',
      textClass: 'text-emerald-600 dark:text-emerald-400',
      pulse: true,
    }
  }
  return {
    label: 'Ready',
    colorClass: 'bg-emerald-500',
    textClass: 'text-emerald-600 dark:text-emerald-400',
    pulse: false,
  }
})

// Vision (Capture) status: Dahlia watches the screen via dahlia-screen-watch.ts, not AIRI's witness.
const visionStatus = computed(() => {
  if (isScreenWatching.value) {
    return {
      label: 'Watching',
      colorClass: 'bg-cyan-500',
      textClass: 'text-cyan-600 dark:text-cyan-400',
      pulse: true,
    }
  }
  if (visionStore.enabled) {
    return {
      label: 'On',
      colorClass: 'bg-emerald-500',
      textClass: 'text-emerald-600 dark:text-emerald-400',
      pulse: false,
    }
  }
  return {
    label: 'Off',
    colorClass: 'bg-neutral-400 dark:bg-neutral-600',
    textClass: 'text-neutral-500 dark:text-neutral-400',
    pulse: false,
  }
})

const pcAwarenessStatus = computed(() => {
  if (pcAwarenessSwitch.value === 'on') {
    return {
      label: 'On',
      colorClass: 'bg-emerald-500',
      textClass: 'text-emerald-600 dark:text-emerald-400',
      pulse: false,
    }
  }
  return {
    label: 'Off',
    colorClass: 'bg-neutral-400 dark:bg-neutral-600',
    textClass: 'text-neutral-500 dark:text-neutral-400',
    pulse: false,
  }
})

// Model Dropdown
const isModelDropdownOpen = ref(false)
const modelDropdownRef = useTemplateRef<HTMLElement>('modelDropdownRef')
onClickOutside(modelDropdownRef, () => {
  isModelDropdownOpen.value = false
})

const activeModelLabel = computed(() => {
  return activeModel.value || 'Gemini 2.5 Pro'
})

const availableModels = computed<Array<{ id: string, name?: string }>>(() => {
  if (providerModels.value && providerModels.value.length > 0)
    return providerModels.value
  return [
    { id: 'gemini-2.5-pro', name: 'Gemini 2.5 Pro' },
    { id: 'gemini-2.5-flash', name: 'Gemini 2.5 Flash' },
    { id: 'claude-3-5-sonnet', name: 'Claude 3.5 Sonnet' },
    { id: 'deepseek-chat', name: 'DeepSeek Chat' },
  ]
})

function selectModel(modelId: string) {
  consciousnessStore.activeModel = modelId
  isModelDropdownOpen.value = false
}

// Context Usage calculation
const sessionTokens = computed(() => {
  return (messages.value || []).reduce((sum, msg) => {
    return sum + messageTokens(msg.content)
  }, 0)
})

const maxContextTokens = computed(() => {
  const model = (activeModel.value || '').toLowerCase()
  if (model.includes('gemini-1.5') || model.includes('gemini-2'))
    return 1000000
  if (model.includes('claude'))
    return 200000
  if (model.includes('gpt-4'))
    return 128000
  if (model.includes('deepseek'))
    return 64000
  return 1000000
})

const contextPercent = computed(() => {
  if (!maxContextTokens.value)
    return 0
  const pct = (sessionTokens.value / maxContextTokens.value) * 100
  return Math.min(100, Math.max(0.1, Math.round(pct * 10) / 10))
})

// Historical Tokens Range Selector (Dahlia's chat index is per person: the signed-in id,
// falling back to the pre-sign-in 'local' chats).
const selectedRange = ref<'today' | 'yesterday' | 'last_week' | 'last_month'>('last_week')
const rangeLabels: Record<string, string> = {
  today: 'Today',
  yesterday: 'Yesterday',
  last_week: 'Last Week',
  last_month: 'Last Month',
}

const rangeTokens = ref<number | null>(null)
const isRangeLoading = ref(false)
const isRangeDropdownOpen = ref(false)
const rangeDropdownRef = useTemplateRef<HTMLElement>('rangeDropdownRef')
onClickOutside(rangeDropdownRef, () => {
  isRangeDropdownOpen.value = false
})

async function calculateRangeTokens() {
  if (isRangeLoading.value)
    return
  isRangeLoading.value = true
  try {
    const uid = userId.value || 'local'
    const index = await chatSessionsRepo.getIndex(uid)
      ?? (uid === 'local' ? null : await chatSessionsRepo.getIndex('local'))
    const sessionIds: string[] = []
    if (index && index.characters) {
      for (const charId of Object.keys(index.characters)) {
        const charSessions = index.characters[charId]
        if (charSessions?.sessions) {
          for (const sid of Object.keys(charSessions.sessions)) {
            sessionIds.push(sid)
          }
        }
      }
    }

    const now = new Date()
    let startLimit = 0
    let endLimit = now.getTime()
    const todayMidnight = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 0, 0, 0, 0)

    if (selectedRange.value === 'today') {
      startLimit = todayMidnight.getTime()
    }
    else if (selectedRange.value === 'yesterday') {
      const yesterdayMidnight = new Date(todayMidnight.getTime() - 24 * 3600 * 1000)
      startLimit = yesterdayMidnight.getTime()
      endLimit = todayMidnight.getTime() - 1
    }
    else if (selectedRange.value === 'last_week') {
      startLimit = todayMidnight.getTime() - 7 * 24 * 3600 * 1000
    }
    else if (selectedRange.value === 'last_month') {
      startLimit = todayMidnight.getTime() - 30 * 24 * 3600 * 1000
    }

    let total = 0
    const BATCH_SIZE = 10
    for (let i = 0; i < sessionIds.length; i += BATCH_SIZE) {
      const batch = sessionIds.slice(i, i + BATCH_SIZE)
      const records = await Promise.all(batch.map(sid => chatSessionsRepo.getSession(sid)))
      for (const session of records) {
        if (!session?.messages || !Array.isArray(session.messages))
          continue
        for (const msg of session.messages) {
          const msgTime = msg.createdAt || session.meta.createdAt
          if (!msgTime || msgTime < startLimit || msgTime > endLimit)
            continue
          total += messageTokens(msg.content)
        }
      }
    }
    rangeTokens.value = total
  }
  catch {
    // Graceful fallback
  }
  finally {
    isRangeLoading.value = false
  }
}

watch(selectedRange, () => {
  void calculateRangeTokens()
}, { immediate: true })

function selectRange(range: 'today' | 'yesterday' | 'last_week' | 'last_month') {
  selectedRange.value = range
  isRangeDropdownOpen.value = false
}
</script>

<template>
  <div class="h-full flex flex-col space-y-3">
    <!-- Two Column Dashboard Grid -->
    <div class="grid grid-cols-2 gap-2.5">
      <!-- Left Column: Model & Tokens -->
      <div
        :class="[
          'p-3 rounded-2xl border',
          'bg-neutral-50/80 dark:bg-neutral-900/60',
          'border-neutral-200/80 dark:border-neutral-800/80',
          'flex flex-col space-y-2.5',
        ]"
      >
        <div class="flex items-center gap-1 text-[11px] text-neutral-800 font-bold dark:text-neutral-100">
          <div class="i-solar:layers-minimalistic-bold text-primary-500" />
          Model & Tokens
        </div>

        <!-- Model dropdown button -->
        <div ref="modelDropdownRef" class="relative">
          <button
            type="button"
            :class="[
              'w-full px-2 py-1.5 rounded-xl border text-left',
              'bg-white dark:bg-neutral-800 border-neutral-200 dark:border-neutral-700',
              'text-[11px] font-semibold text-neutral-800 dark:text-neutral-100',
              'flex items-center justify-between shadow-sm cursor-pointer',
            ]"
            @click="isModelDropdownOpen = !isModelDropdownOpen"
          >
            <span class="flex items-center gap-1.5 truncate">
              <div class="i-solar:stars-bold flex-shrink-0 text-xs text-cyan-500" />
              <span class="truncate">{{ activeModelLabel }}</span>
            </span>
            <div class="i-solar:alt-arrow-down-linear text-xs text-neutral-400" />
          </button>

          <!-- Model options dropdown menu -->
          <div
            v-if="isModelDropdownOpen"
            class="absolute left-0 top-full z-50 mt-1 max-h-48 w-full flex flex-col overflow-y-auto border border-neutral-200 rounded-xl bg-white py-1 shadow-xl dark:border-neutral-700 dark:bg-neutral-800"
          >
            <button
              v-for="model in availableModels"
              :key="model.id"
              type="button"
              :class="[
                'px-2.5 py-1.5 text-[11px] text-left cursor-pointer transition flex items-center justify-between truncate',
                consciousnessStore.activeModel === model.id
                  ? 'text-primary-600 dark:text-primary-400 bg-primary-50 dark:bg-primary-950/40 font-bold'
                  : 'text-neutral-700 dark:text-neutral-300 hover:bg-neutral-100 dark:hover:bg-neutral-700/60',
              ]"
              @click="selectModel(model.id)"
            >
              <span class="truncate">{{ model.name || model.id }}</span>
              <div v-if="consciousnessStore.activeModel === model.id" class="i-solar:check-read-linear ml-1 shrink-0 text-xs text-primary-500" />
            </button>
          </div>
        </div>

        <!-- Context Usage Bar -->
        <div class="space-y-1">
          <div class="flex items-center justify-between text-[10px]">
            <span class="text-neutral-500 dark:text-neutral-400">Context Usage</span>
            <span class="text-primary-600 font-bold font-mono dark:text-primary-400">{{ contextPercent }}%</span>
          </div>
          <div class="h-1.5 w-full overflow-hidden rounded-full bg-neutral-200/80 dark:bg-neutral-800">
            <div
              class="h-full rounded-full bg-primary-500 transition-all duration-300"
              :style="{ width: `${contextPercent}%` }"
            />
          </div>
          <div class="text-right text-[9px] text-neutral-400 font-mono">
            {{ sessionTokens.toLocaleString() }} / {{ maxContextTokens.toLocaleString() }}
          </div>
        </div>

        <!-- Time Range Selector & Historical Tokens -->
        <div ref="rangeDropdownRef" class="relative mt-auto pt-1">
          <button
            type="button"
            :class="[
              'w-full px-2 py-1 rounded-lg border text-left',
              'bg-neutral-100/70 dark:bg-neutral-800/70 border-neutral-200/80 dark:border-neutral-700/80',
              'text-[10px] text-neutral-600 dark:text-neutral-300',
              'flex items-center justify-between cursor-pointer',
            ]"
            @click="isRangeDropdownOpen = !isRangeDropdownOpen"
          >
            <span>Range: <strong class="text-neutral-900 dark:text-neutral-100">{{ rangeLabels[selectedRange] }}</strong></span>
            <div class="i-solar:alt-arrow-down-linear text-[10px] text-neutral-400" />
          </button>

          <!-- Range Dropdown -->
          <div
            v-if="isRangeDropdownOpen"
            class="absolute bottom-full left-0 z-50 mb-1 w-full flex flex-col border border-neutral-200 rounded-xl bg-white py-1 shadow-xl dark:border-neutral-700 dark:bg-neutral-800"
          >
            <button
              v-for="r in (['today', 'yesterday', 'last_week', 'last_month'] as const)"
              :key="r"
              type="button"
              :class="[
                'px-2.5 py-1 text-[10px] text-left cursor-pointer transition flex items-center justify-between',
                selectedRange === r
                  ? 'text-primary-600 dark:text-primary-400 bg-primary-50 dark:bg-primary-950/40 font-bold'
                  : 'text-neutral-700 dark:text-neutral-300 hover:bg-neutral-100 dark:hover:bg-neutral-700/60',
              ]"
              @click="selectRange(r)"
            >
              <span>{{ rangeLabels[r] }}</span>
              <div v-if="selectedRange === r" class="i-solar:check-read-linear text-[10px] text-primary-500" />
            </button>
          </div>

          <div class="mt-1 text-center text-[9px] text-neutral-400 font-mono">
            <span v-if="isRangeLoading" class="i-svg-spinners:ring-resize mr-1 inline-block text-[8px]" />
            <span>{{ rangeTokens !== null ? `${rangeTokens.toLocaleString()} tokens` : 'Loading...' }}</span>
          </div>
        </div>
      </div>

      <!-- Right Column: Runtime & Health -->
      <div
        :class="[
          'p-3 rounded-2xl border',
          'bg-neutral-50/80 dark:bg-neutral-900/60',
          'border-neutral-200/80 dark:border-neutral-800/80',
          'flex flex-col space-y-2.5',
        ]"
      >
        <div class="flex items-center gap-1 text-[11px] text-neutral-800 font-bold dark:text-neutral-100">
          <div class="i-solar:heart-pulse-bold text-primary-500" />
          Runtime & Health
        </div>

        <!-- Hardware & Resource Specs (Dahlia's main-process PC state + renderer-local readings) -->
        <div class="text-[10px] space-y-2">
          <div class="flex items-center justify-between">
            <span class="flex items-center gap-1 text-neutral-500 dark:text-neutral-400">
              <div class="i-solar:cpu-bolt-bold text-xs text-neutral-400" />
              CPU (PC)
            </span>
            <span class="text-neutral-700 font-semibold font-mono dark:text-neutral-200">
              {{ formatLoad(pcLoad.cpu) }}
            </span>
          </div>

          <div class="flex items-center justify-between">
            <span class="flex items-center gap-1 text-neutral-500 dark:text-neutral-400">
              <div class="i-solar:server-square-bold text-xs text-neutral-400" />
              Memory (PC)
            </span>
            <span class="text-neutral-700 font-semibold font-mono dark:text-neutral-200">
              {{ formatLoad(pcLoad.memory) }}
            </span>
          </div>

          <div class="flex items-center justify-between">
            <span class="flex items-center gap-1 text-neutral-500 dark:text-neutral-400">
              <div class="i-solar:videocard-bold text-xs text-neutral-400" />
              GPU ({{ gpuEngineLabel }})
            </span>
            <span class="text-neutral-700 font-semibold font-mono dark:text-neutral-200">
              {{ formatLoad(pcLoad.gpu) }}
            </span>
          </div>

          <div class="flex items-center justify-between">
            <span class="flex items-center gap-1 text-neutral-500 dark:text-neutral-400">
              <div class="i-solar:server-square-bold text-xs text-neutral-400" />
              RAM (App)
            </span>
            <span class="text-neutral-700 font-semibold font-mono dark:text-neutral-200">
              {{ appRamMb }} MB
            </span>
          </div>
        </div>

        <!-- Service Indicators -->
        <div class="border-t border-neutral-200/60 pt-2 text-[10px] space-y-1.5 dark:border-neutral-800/60">
          <div class="flex items-center justify-between">
            <span class="text-neutral-500 dark:text-neutral-400">Stage Renderer</span>
            <span :class="['flex items-center gap-1 text-[9px] font-medium font-mono', stageRendererStatus.textClass]">
              <span
                :class="[
                  'h-1.5 w-1.5 rounded-full',
                  stageRendererStatus.colorClass,
                  stageRendererStatus.pulse ? 'animate-pulse' : '',
                ]"
              />
              {{ stageRendererStatus.label }}
            </span>
          </div>

          <div class="flex items-center justify-between">
            <span class="text-neutral-500 dark:text-neutral-400">Voice / TTS</span>
            <span :class="['flex items-center gap-1 text-[9px] font-medium font-mono', voiceTtsStatus.textClass]">
              <span
                :class="[
                  'h-1.5 w-1.5 rounded-full',
                  voiceTtsStatus.colorClass,
                  voiceTtsStatus.pulse ? 'animate-pulse' : '',
                ]"
              />
              {{ voiceTtsStatus.label }}
            </span>
          </div>

          <div class="flex items-center justify-between">
            <span class="text-neutral-500 dark:text-neutral-400">Vision (Capture)</span>
            <span :class="['flex items-center gap-1 text-[9px] font-medium font-mono', visionStatus.textClass]">
              <span
                :class="[
                  'h-1.5 w-1.5 rounded-full',
                  visionStatus.colorClass,
                  visionStatus.pulse ? 'animate-pulse' : '',
                ]"
              />
              {{ visionStatus.label }}
            </span>
          </div>

          <div class="flex items-center justify-between">
            <span class="text-neutral-500 dark:text-neutral-400">PC Awareness</span>
            <span :class="['flex items-center gap-1 text-[9px] font-medium font-mono', pcAwarenessStatus.textClass]">
              <span
                :class="[
                  'h-1.5 w-1.5 rounded-full',
                  pcAwarenessStatus.colorClass,
                  pcAwarenessStatus.pulse ? 'animate-pulse' : '',
                ]"
              />
              {{ pcAwarenessStatus.label }}
            </span>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
