<script setup lang="ts">
import type { DisplayModel } from '../../../../stores/display-models'

import { Button } from '@proj-airi/ui'
import { refDebounced, useFileDialog } from '@vueuse/core'
import { storeToRefs } from 'pinia'
import { DropdownMenuContent, DropdownMenuItem, DropdownMenuPortal, DropdownMenuRoot, DropdownMenuTrigger, EditableArea, EditableEditTrigger, EditableInput, EditablePreview, EditableRoot, EditableSubmitTrigger } from 'reka-ui'
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'

import { DisplayModelFormat, useDisplayModelsStore } from '../../../../stores/display-models'

const props = defineProps<{
  selectedModel?: DisplayModel
}>()
const emits = defineEmits<{
  (e: 'close', value: void): void
  (e: 'pick', value: DisplayModel | undefined): void
}>()

const displayModelStore = useDisplayModelsStore()
const { displayModelsFromIndexedDBLoading, displayModels } = storeToRefs(displayModelStore)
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
  let result = [...displayModels.value]

  const rawQuery = debouncedSearchQuery.value.trim().toLowerCase()
  if (rawQuery) {
    const terms = rawQuery.split(/\s+/).filter(Boolean)
    result = result.filter(model => terms.every(term => buildDisplayModelSearchKey(model).includes(term)))
  }

  // Newest imports first, matching the store's IndexedDB ordering.
  result.sort((a, b) => b.importedAt - a.importedAt)
  return result
})

async function handleRemoveModel(model: { id: string }) {
  await displayModelStore.removeDisplayModel(model.id)
}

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

async function handleAddVRMModel(file: FileList | null) {
  if (file === null || file.length === 0)
    return
  if (!file[0].name.endsWith('.vrm'))
    return

  // NOTICE:
  // Keep this await: the returned model id is only safe to highlight after
  // addDisplayModel has updated the store, or pick can race the import.
  // Source/context: model selector import flow -> settings model pick.
  // Removal condition: addDisplayModel becomes synchronous or pick waits on import state.
  const displayModel = await displayModelStore.addDisplayModel(DisplayModelFormat.VRM, file[0])
  highlightDisplayModelCard.value = displayModel.id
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

const mapFormatRenderer: Record<DisplayModelFormat, string> = {
  [DisplayModelFormat.VRM]: 'VRM',
}

const vrmDialog = useFileDialog({ accept: '.vrm', multiple: false, reset: true })

vrmDialog.onChange(handleAddVRMModel)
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
        <button
          bg="neutral-400/20 hover:neutral-400/45 active:neutral-400/60 dark:neutral-700/50 hover:dark:neutral-700/65 active:dark:neutral-700/90"
          flex items-center justify-center gap-1 rounded-lg px-2 py-1 backdrop-blur-sm
          transition="colors duration-200 ease-in-out"
          :aria-label="t('settings.model-select.select-model.import-aria')"
          @click="vrmDialog.open()"
        >
          <div i-solar:add-circle-bold />
          <div>{{ t('settings.model-select.select-model.import') }}</div>
        </button>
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
    <div v-if="displayModelsFromIndexedDBLoading">
      {{ t('settings.model-select.select-model.loading') }}
    </div>
    <div v-else-if="filteredModels.length === 0" text="sm neutral-400 dark:neutral-600" px-1 py-4 text-center>
      <span v-if="debouncedSearchQuery.trim()">{{ t('settings.model-select.select-model.no-results', { query: debouncedSearchQuery.trim() }) }}</span>
      <span v-else>{{ t('settings.model-select.select-model.empty') }}</span>
    </div>
    <div v-else class="flex-1 overflow-x-auto overflow-y-hidden md:flex-none sm:overflow-x-hidden sm:overflow-y-scroll" h-full w-full>
      <div class="w-full flex gap-2 md:grid lg:grid-cols-2 md:grid-cols-1 lg:max-h-80dvh">
        <div
          v-for="(model) of filteredModels"
          :key="model.id"
          v-auto-animate
          relative gap-2
          class="block h-full w-full md:flex md:flex-row"
          @click="() => highlightDisplayModelCard = model.id"
        >
          <div absolute left-3 top-4 z-1>
            <DropdownMenuRoot>
              <DropdownMenuTrigger
                :class="[
                  'bg-neutral-900/20 hover:bg-neutral-900/45 active:bg-neutral-900/60 dark:bg-neutral-950/50 hover:dark:bg-neutral-900/65 active:dark:bg-neutral-900/90',
                ]"
                text="white"
                h-7 w-7 flex items-center justify-center rounded-lg backdrop-blur-sm
                transition="colors duration-200 ease-in-out"
                :aria-label="t('settings.model-select.select-model.options-aria')"
              >
                <div i-solar:menu-dots-bold />
              </DropdownMenuTrigger>
              <DropdownMenuPortal>
                <DropdownMenuContent
                  :class="[
                    'will-change-[opacity,transform] z-10000 max-w-45 rounded-lg p-0.5 text-white shadow-md outline-none data-[side=bottom]:animate-slideUpAndFade data-[side=left]:animate-slideRightAndFade data-[side=right]:animate-slideLeftAndFade data-[side=top]:animate-slideDownAndFade dark:text-black',
                    'bg-neutral-900/30 dark:bg-neutral-950/50',
                    'backdrop-blur-sm',
                  ]"
                  transition="colors duration-200 ease-in-out"
                  align="start"
                  side="bottom"
                  :side-offset="4"
                >
                  <DropdownMenuItem
                    :class="[
                      'relative flex cursor-pointer select-none items-center rounded-md px-3 py-2 text-base leading-none outline-none data-[disabled]:pointer-events-none sm:text-sm',
                      'data-[highlighted]:bg-red-900/20 dark:data-[highlighted]:bg-red-100/20',
                      'text-white dark:text-white data-[highlighted]:text-red-200 dark:data-[highlighted]:text-red-200',
                    ]"
                    transition="colors duration-200 ease-in-out"
                  >
                    <button flex items-center gap-1 outline-none @click="handleRemoveModel(model)">
                      <div i-solar:trash-bin-minimalistic-bold-duotone />
                      <div>{{ t('settings.model-select.select-model.remove') }}</div>
                    </button>
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenuPortal>
            </DropdownMenuRoot>
          </div>
          <div
            class="h-full min-w-80 w-full lg:min-h-60 md:min-w-70 sm:min-w-65"
            aspect="12/16"
            px-1 py-2
          >
            <img
              v-if="model.previewImage"
              :src="model.previewImage"
              draggable="false"
              :class="[
                'h-full w-full rounded-xl object-cover',
                'transition-all duration-200 ease-in-out',
                highlightDisplayModelCard && highlightDisplayModelCard === model.id ? 'ring-3 ring-primary-400' : 'ring-0 ring-transparent',
              ]"
            >
            <div v-else bg="neutral-100 dark:neutral-900" relative h-full w-full flex flex-col items-center justify-center gap-2 overflow-hidden rounded-xl :class="[highlightDisplayModelCard && highlightDisplayModelCard === model.id ? 'ring-3 ring-primary-400' : 'ring-0 ring-transparent']" transition="all duration-200 ease-in-out">
              <div i-solar:question-square-bold-duotone text-4xl opacity-75 />
              <div translate-y="100%" absolute top-0 flex flex-col translate-x--7 rotate-45 scale-250 gap-0 opacity-5>
                <div text="sm sm:sm" translate-x-7 translate-y--2 text-nowrap>
                  unavailable Preview unavailable Preview
                </div>
                <div text="sm sm:sm" translate-x-0 translate-y--0 text-nowrap>
                  Preview unavailable Preview unavailable
                </div>
                <div text="sm sm:sm" translate-x--7 translate-y-2 text-nowrap>
                  unavailable Preview unavailable Preview
                </div>
              </div>
            </div>
          </div>
          <div w-full flex flex-col>
            <div w-full flex-1 px-2 py-4>
              <EditableRoot
                v-slot="{ isEditing }"
                :default-value="model.name"
                :placeholder="t('settings.model-select.select-model.rename.placeholder')"
                class="flex gap-2"
                auto-resize
              >
                <EditableArea class="w-[calc(100%-8px-1rem)] dark:text-white">
                  <EditablePreview class="line-clamp-1 w-[calc(100%-8px)] overflow-hidden text-ellipsis" />
                  <EditableInput class="w-[calc(100%-8px)]! placeholder:text-neutral-700 dark:placeholder:text-neutral-600" />
                </EditableArea>
                <EditableEditTrigger v-if="!isEditing">
                  <div i-solar:pen-2-line-duotone opacity-50 />
                </EditableEditTrigger>
                <div v-else class="flex gap-2">
                  <EditableSubmitTrigger>
                    <div i-solar:check-read-line-duotone opacity-50 />
                  </EditableSubmitTrigger>
                </div>
              </EditableRoot>
              <div flex items-center gap-1 text="neutral-400 dark:neutral-600">
                <div i-solar:tag-horizontal-bold />
                <div>{{ mapFormatRenderer[model.format] }}</div>
              </div>
            </div>
            <Button class="hidden md:block" @click="handlePick(model)">
              {{ t('settings.model-select.select-model.select') }}
            </Button>
          </div>
        </div>
      </div>
    </div>
    <Button class="block md:hidden" @click="handleMobilePick()">
      {{ t('settings.model-select.select-model.confirm') }}
    </Button>
  </div>
</template>
