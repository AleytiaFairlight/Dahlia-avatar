/**
 * The marker of the button that opens the model picker. The display models live in that dialog,
 * so a settings search result for a model points to this button.
 */
export const MODEL_PICKER_SEARCH_KEY = 'display-model-picker'

// Dahlia: VRM is the only model format; AIRI's Spine, Tachie, MMD, Live2D, and Godot renderers are not in the apps.
export type ModelSettingsRuntimeRenderer = 'disabled' | 'vrm'
export type ModelSettingsRuntimePhase = 'pending' | 'loading' | 'binding' | 'mounted' | 'no-model' | 'error'

export interface ModelSettingsRuntimeSnapshot {
  ownerInstanceId: string
  renderer: ModelSettingsRuntimeRenderer
  phase: ModelSettingsRuntimePhase
  controlsLocked: boolean
  previewAvailable: boolean
  canCapturePreview: boolean
  lastError?: string
  updatedAt: number
}

export function createEmptyModelSettingsRuntimeSnapshot(
  overrides: Partial<ModelSettingsRuntimeSnapshot> = {},
): ModelSettingsRuntimeSnapshot {
  return {
    ownerInstanceId: '',
    renderer: 'disabled',
    phase: 'pending',
    controlsLocked: false,
    previewAvailable: false,
    canCapturePreview: false,
    updatedAt: 0,
    ...overrides,
  }
}
