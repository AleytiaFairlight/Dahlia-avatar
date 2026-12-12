<script setup lang="ts">
import type { DisplayModel } from '../../../../stores/display-models'

import { Button } from '@proj-airi/ui'
import { refDebounced } from '@vueuse/core'
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'

import ModelCard from './model-card.vue'
import ModelImportMenu from './model-import-menu.vue'

import { DisplayModelFormat, useDisplayModelsStore } from '../../../../stores/display-models'
import { useListedDisplayModels } from './use-listed-display-models'

const props = defineProps<{
  selectedModel?: DisplayModel
}>()
const emits = defineEmits<{
  (e: 'close', value: void): void
  (e: 'pick', value: DisplayModel | undefined): void
}>()

const displayModelStore = useDisplayModelsStore()
const { listedModels, loading } = useListedDisplayModels()
const { t } = useI18n()
const router = useRouter()

// Text search over the local library (dasilva model-selector search, VRM-only:
// no format tabs, no external catalog, no cloud models).
const searchQuery = ref('')
const debouncedSearchQuery = refDebounced(searchQuery, 150)

// Dahlia's display-models store does not export a search-key helper, so the
// VRM-only key builder lives here to keep this change to the dialog files.
function buildDisplayModelSearchKey(model: Pick<DisplayModel, 'id' | 'name' | 'format'>): string {
  const parts: string[] = []

  if (model.name)
    parts.push(String(model.name))

  if (model.id)
    parts.push(String(model.id))

  if (model.format) {
    parts.push(String(model.format))
    // Alias so both "vrm" and "3d" match VRM models.
    parts.push('vrm 3d')
  }

  return parts.join(' ').toLowerCase()
}

const filteredModels = computed(() => {
  let result = [...listedModels.value]

  const rawQuery = debouncedSearchQuery.value.trim().toLowerCase()
  if (rawQuery) {
    const terms = rawQuery.split(/\s+/).filter(Boolean)
    result = result.filter(model => terms.every(term => buildDisplayModelSearchKey(model).includes(term)))
  }

  // The store lists newest imports first; listedModels keeps that order.
  return result
})

const highlightDisplayModelCard = ref<string | undefined>(props.selectedModel?.id)

watch(() => props.selectedModel?.id, (modelId) => {
  highlightDisplayModelCard.value = modelId
}, { immediate: true })

async function pickById(id: string | undefined) {
  if (!id)
    return emits('pick', undefined)

  try {
    // A model missing from this device resolves to undefined. The dialog stays open on failure.
    emits('pick', await displayModelStore.ensureDisplayModelAvailable(id))
    emits('close', undefined)
  }
  catch (error) {
    console.error('[model-selector] failed to pick the selected model:', error)
  }
}

function handlePick(m: { id: string }) {
  highlightDisplayModelCard.value = m.id
  return pickById(m.id)
}

function handleMobilePick() {
  return pickById(highlightDisplayModelCard.value)
}

// The full catalog lives on the Models explore page (route settingsEntry is
// false, so navigate by path directly). The dialog closes first.
function handleNavigateToExplore() {
  emits('close', undefined)
  router.push('/settings/models/explore')
}

// Download a VRM from a direct file URL (dasilva model-selector VRM download
// branch, adapted: no catalog server, VRM only). The store generates the VRM
// preview thumbnail during addDisplayModel.
const downloadUrl = ref('')
const isDownloadingUrl = ref(false)
const downloadUrlError = ref<string | null>(null)

function filenameFromModelUrl(url: string): string | undefined {
  try {
    const pathname = new URL(url).pathname
    const last = pathname.split('/').filter(Boolean).pop()
    return last ? decodeURIComponent(last) : undefined
  }
  catch {
    return undefined
  }
}

async function handleDownloadVrmFromUrl() {
  const url = downloadUrl.value.trim()
  downloadUrlError.value = null
  if (!url)
    return

  if (!/^https?:\/\//i.test(url)) {
    downloadUrlError.value = t('settings.model-select.select-model.download-invalid-url', 'Enter a valid http(s) URL to a .vrm file.')
    return
  }

  const filename = filenameFromModelUrl(url)
  if (!filename || !filename.toLowerCase().endsWith('.vrm')) {
    downloadUrlError.value = t('settings.model-select.select-model.download-not-vrm-url', 'The URL must point directly to a .vrm file.')
    return
  }

  isDownloadingUrl.value = true
  try {
    const res = await fetch(url)
    if (!res.ok)
      throw new Error(`HTTP ${res.status}`)

    const blob = await res.blob()
    const file = new File([blob], filename, { type: blob.type || 'model/vrm' })
    const displayModel = await displayModelStore.addDisplayModel(DisplayModelFormat.VRM, file)
    highlightDisplayModelCard.value = displayModel.id
    downloadUrl.value = ''
  }
  catch (error) {
    console.error('[model-selector] failed to download VRM from URL:', error)
    downloadUrlError.value = error instanceof Error
      ? t('settings.model-select.select-model.download-failed-detail', { error: error.message })
      : t('settings.model-select.select-model.download-failed')
  }
  finally {
    isDownloadingUrl.value = false
  }
}
</script>

<template>
  <div pt="4 sm:0" gap="4 sm:6" h-full flex flex-col>
    <div flex items-center>
      <div w-full flex-1 text-xl>
        {{ t('settings.model-select.select-model.title') }}
      </div>
      <div flex items-center gap-2>
        <button
          bg="neutral-400/20 hover:neutral-400/45 active:neutral-400/60 dark:neutral-700/50 hover:dark:neutral-700/65 active:dark:neutral-700/90"
          flex items-center justify-center gap-1 rounded-lg px-2 py-1 backdrop-blur-sm
          transition="colors duration-200 ease-in-out"
          :aria-label="t('settings.model-select.select-model.tabs.explore')"
          @click="handleNavigateToExplore"
        >
          <div i-solar:compass-bold-duotone />
          <div>{{ t('settings.model-select.select-model.tabs.explore') }}</div>
        </button>
        <!-- File import lives in the menu (VRM-only follow-up there); the URL row stays in this dialog because a dropdown menu cannot host a validated URL input. -->
        <!-- The import marks the new model, so the user can pick it at once. -->
        <ModelImportMenu @imported="id => highlightDisplayModelCard = id" />
      </div>
    </div>
    <div flex flex-col gap-2>
      <div relative flex-1>
        <div class="i-solar:magnifer-linear absolute left-3 top-1/2 translate-y-[-50%] opacity-50" />
        <input
          v-model="searchQuery"
          type="text"
          :placeholder="t('settings.model-select.select-model.search-placeholder')"
          class="w-full border border-transparent rounded-lg bg-neutral-100 py-1.5 pl-9 pr-3 outline-none transition-all focus:border-primary-400 dark:bg-neutral-800"
        >
      </div>
      <div flex flex-col gap-1>
        <div flex items-center gap-2>
          <input
            v-model="downloadUrl"
            type="url"
            :placeholder="t('settings.model-select.select-model.download-url-placeholder')"
            class="w-full flex-1 border border-transparent rounded-lg bg-neutral-100 px-3 py-1.5 outline-none transition-all focus:border-primary-400 dark:bg-neutral-800"
            @keyup.enter="handleDownloadVrmFromUrl"
          >
          <Button :disabled="isDownloadingUrl || !downloadUrl.trim()" @click="handleDownloadVrmFromUrl">
            {{ isDownloadingUrl ? t('settings.model-select.select-model.downloading') : t('settings.model-select.select-model.download') }}
          </Button>
        </div>
        <div v-if="downloadUrlError" text="xs red-500">
          {{ downloadUrlError }}
        </div>
      </div>
    </div>
    <div v-if="loading">
      {{ t('settings.model-select.select-model.loading') }}
    </div>
    <div v-else-if="filteredModels.length === 0" text="sm neutral-400 dark:neutral-600" px-1 py-4 text-center>
      <span v-if="debouncedSearchQuery.trim()">{{ t('settings.model-select.select-model.no-results', { query: debouncedSearchQuery.trim() }) }}</span>
      <span v-else>{{ t('settings.model-select.select-model.empty') }}</span>
    </div>
    <div v-else class="flex-1 overflow-x-auto overflow-y-hidden md:flex-none sm:overflow-x-hidden sm:overflow-y-scroll" h-full w-full>
      <div class="w-full flex gap-2 md:grid lg:grid-cols-2 md:grid-cols-1 lg:max-h-80dvh">
        <ModelCard
          v-for="(model) of filteredModels"
          :key="model.id"
          :model="model"
          :highlighted="highlightDisplayModelCard === model.id"
          class="block h-full w-full md:flex md:flex-row"
          @click="() => highlightDisplayModelCard = model.id"
        >
          <Button class="hidden md:block" @click="handlePick(model)">
            {{ t('settings.model-select.select-model.select') }}
          </Button>
        </ModelCard>
      </div>
    </div>
    <Button class="block md:hidden" @click="handleMobilePick()">
      {{ t('settings.model-select.select-model.confirm') }}
    </Button>
  </div>
</template>
