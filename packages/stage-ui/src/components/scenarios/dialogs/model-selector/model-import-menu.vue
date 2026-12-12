<script setup lang="ts">
import { useFileDialog } from '@vueuse/core'
import { DropdownMenuContent, DropdownMenuItem, DropdownMenuPortal, DropdownMenuRoot, DropdownMenuTrigger } from 'reka-ui'
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'

import { DisplayModelFormat, useDisplayModelsStore } from '../../../../stores/display-models'

const emit = defineEmits<{
  /** A model is in the store now. The model picker marks it, so the user can pick it at once. */
  imported: [modelId: string]
}>()

const displayModelStore = useDisplayModelsStore()
const { t } = useI18n()

const pendingFile = ref<File | null>(null)

async function handleAddVRMModel(file: FileList | null) {
  if (file === null || file.length === 0)
    return
  if (!file[0].name.endsWith('.vrm'))
    return

  pendingFile.value = file[0]

  // NOTICE:
  // Keep this await. Model picking can happen immediately after import from this dialog.
  // If addDisplayModel is fire-and-forget, updateStageModel may read the new display-model id
  // before IndexedDB or the in-memory displayModels list is ready and fall back to the default model.
  // Source/context: model selector import flow -> settings model pick -> settings-stage-model.getDisplayModel().
  // Removal condition: addDisplayModel becomes a synchronous transaction or pick is blocked by explicit import state.
  const displayModel = await displayModelStore.addDisplayModel(DisplayModelFormat.VRM, pendingFile.value)
  emit('imported', displayModel.id)
  pendingFile.value = null
}

const vrmDialog = useFileDialog({ accept: '.vrm', multiple: false, reset: true })

vrmDialog.onChange(handleAddVRMModel)
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger
      bg="neutral-400/20 hover:neutral-400/45 active:neutral-400/60 dark:neutral-700/50 hover:dark:neutral-700/65 active:dark:neutral-700/90"
      flex items-center justify-center gap-1 rounded-lg px-2 py-1 backdrop-blur-sm
      transition="colors duration-200 ease-in-out"
      :aria-label="t('settings.model-select.select-model.import-aria')"
    >
      <div i-solar:add-circle-bold />
      <div>{{ t('settings.model-select.select-model.import') }}</div>
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        class="will-change-[opacity,transform] z-10000 max-w-45 rounded-lg p-0.5 shadow-md outline-none data-[side=bottom]:animate-slideUpAndFade data-[side=left]:animate-slideRightAndFade data-[side=right]:animate-slideLeftAndFade data-[side=top]:animate-slideDownAndFade"
        bg="neutral-100/50 dark:neutral-950/50"
        transition="colors duration-200 ease-in-out"
        backdrop-blur-sm
        align="end"
        side="bottom"
        :side-offset="8"
      >
        <DropdownMenuItem
          :class="[
            'data-[disabled]:text-mauve8 relative flex cursor-pointer select-none items-center rounded-md px-3 py-2 leading-none outline-none data-[disabled]:pointer-events-none',
            'text-base sm:text-sm',
            'data-[highlighted]:bg-primary-300/20 dark:data-[highlighted]:bg-primary-100/20',
            'data-[highlighted]:text-primary-400 dark:data-[highlighted]:text-primary-200',
          ]"
          transition="colors duration-200 ease-in-out" @click="vrmDialog.open()"
        >
          VRM
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
