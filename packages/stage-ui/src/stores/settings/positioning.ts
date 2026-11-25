import { useLocalStorageManualReset } from '@proj-airi/stage-shared/composables'
import { useThreeViewControl } from '@proj-airi/stage-ui-three'
import { defineStore } from 'pinia'

export interface PositionScale {
  x: number
  y: number
  scale: number
}

/**
 * VRM-only thin adapter over Dahlia's camera / view-control stores.
 *
 * Preserves the `usePositioningStore` contract (`positions` / `getPosition` /
 * `setPosition` / `resetState`) that the stage radial menu's framing presets
 * were calibrated against in dasilva333/airi, but drives Dahlia's actual VRM
 * camera instead of AIRI's removed per-model positioning state.
 *
 * Unit mapping (grounded in AIRI's own ThreeScene consumption):
 * - `scale` -> `cameraDistance` 1:1. AIRI bound its `scale` prop straight onto
 *   `:camera-distance` (ThreeScene.vue `camera-distance="props.scale"`), so the
 *   calibrated preset scales (Full 2.5 / Bust 1.0 / Face 0.7) are metres of
 *   camera distance. Bust 1.0 equals Dahlia's `DEFAULT_CAMERA_DISTANCE`.
 * - `y` -> `modelOffset.y = y / 100`. AIRI derived its model offset as
 *   `props.yOffset / 100` (ThreeScene.vue), so the calibrated preset offsets
 *   (Full +20 / Bust -15 / Face -18) become +0.2m / -0.15m / -0.18m.
 * - `x` -> `modelOffset.x = x / 100` by symmetry (all VRM presets use `x: 0`).
 *
 * Clamping is inherited from `useThreeViewControl().set()`.
 *
 * Dropped vs AIRI: the `:dating-sim` key suffix (this fork has no dating-sim
 * store) and per-engine branching (this fork is VRM-only).
 */
export const usePositioningStore = defineStore('positioning', () => {
  const positions = useLocalStorageManualReset<Record<string, PositionScale>>('settings/positioning/models', {})
  const viewControl = useThreeViewControl()

  function getPosition(key: string): PositionScale {
    return positions.value[key] || { x: 0, y: 0, scale: 1 }
  }

  function setPosition(key: string, data: PositionScale) {
    positions.value = { ...positions.value, [key]: data }
    // Push the calibrated framing onto Dahlia's VRM camera.
    viewControl.set('x', data.x / 100)
    viewControl.set('y', data.y / 100)
    viewControl.set('cameraDistance', data.scale)
  }

  function resetState() {
    positions.reset()
    viewControl.set('x')
    viewControl.set('y')
    viewControl.set('cameraDistance')
  }

  return {
    positions,
    getPosition,
    setPosition,
    resetState,
  }
})
