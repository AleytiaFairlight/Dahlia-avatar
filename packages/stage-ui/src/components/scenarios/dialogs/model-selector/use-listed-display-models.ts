import type { DisplayModelFormat } from '../../../../stores/display-models'

import { storeToRefs } from 'pinia'
import { computed, onMounted } from 'vue'

import { useDisplayModelsStore } from '../../../../stores/display-models'

/** One display model in a list: a model on this device. */
export interface ListedDisplayModel {
  id: string
  name: string
  format: DisplayModelFormat
  previewImage?: string
}

/**
 * Gives the display models that a list shows: the models on this device.
 */
export function useListedDisplayModels() {
  const displayModelStore = useDisplayModelsStore()
  const { displayModels, displayModelsFromIndexedDBLoading } = storeToRefs(displayModelStore)

  const listedModels = computed<ListedDisplayModel[]>(() => [
    ...displayModels.value.map(model => ({ id: model.id, name: model.name, format: model.format, previewImage: model.previewImage })),
  ])

  onMounted(() => displayModelStore.loadDisplayModelsFromIndexedDB())

  return { listedModels, loading: displayModelsFromIndexedDBLoading }
}
