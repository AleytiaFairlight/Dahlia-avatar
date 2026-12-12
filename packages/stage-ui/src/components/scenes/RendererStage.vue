<script setup lang="ts">
import type { HeadPoseData } from './HeadTetheredRadialMenu.vue'

import { ref } from 'vue'

import HeadTetheredRadialMenu from './HeadTetheredRadialMenu.vue'

/**
 * VRM-only stage host for the head-tethered radial menu.
 *
 * Dahlia's stages (`WidgetStage` / `Stage.vue`, mounted by both the desktop
 * stage window and Kirie) own their own VRM renderers, so this component does
 * NOT duplicate them: it is a thin trigger + passthrough shell. Adopt it by
 * mounting it over a stage and passing the viewer ref as `sceneRef`.
 *
 * Slimmed from dasilva333/airi `RendererStage.vue` (aa8d8d148). Deliberately
 * dropped, with reasons:
 * - Multi-engine scene components and refs: this fork removed all non-VRM
 *   renderers (VRM is the only renderer).
 * - `HeadTetheredCaption`, `HeadTetheredCanvas2D`, `DatingSimOverlay`,
 *   `StickerStack`: sibling overlays owned by Dahlia's own `Stage.vue`.
 * - Stage capture / screenshot / compositing / crop helpers, broadcast
 *   channels (`airi:stage-capture`, `airi-stage-model-ready`), dating-sim
 *   event bridge: renderer-host concerns that live in Dahlia's stage hosts.
 * - `componentState` model, `canvasElement` / `captureFrame` /
 *   `readRenderTargetRegionAtClientPoint` exposes, `vrmViewerRef` and friends:
 *   owned by the real stage (`Stage.vue` exposes its own).
 * - Renderer emits (`hitAreaHover`, `scaleChange`, `offsetChange`,
 *   `animationFinished`, `animationPlayStatus`): renderer-specific; only the
 *   radial-menu emit contract is kept, including the `applyFraming` 2-line
 *   hunk (emit def + `@apply-framing` binding) ported from aa8d8d148.
 */
interface RadialMenuDisplayBounds {
  x?: number
  y?: number
  width?: number
  height?: number
}
interface RadialMenuDisplay {
  bounds?: RadialMenuDisplayBounds
  size?: RadialMenuDisplayBounds
  isPrimary?: boolean
}
const props = withDefaults(defineProps<{
  /** Viewer ref exposing an optional `getHeadPose`; falls back to viewport center. */
  sceneRef?: { getHeadPose?: () => HeadPoseData | null | undefined } | null
  /** Passed to the menu for the VRM framing-preset guard. */
  stageModelRenderer?: string
  showBackground?: boolean
  showModel?: boolean
  monitorCount?: number
  activeMonitor?: number
  radialMenuEnabled?: boolean
  displays?: RadialMenuDisplay[]
}>(), {
  sceneRef: null,
  stageModelRenderer: 'vrm',
  showBackground: true,
  showModel: true,
  monitorCount: 1,
  activeMonitor: 1,
  radialMenuEnabled: true,
  displays: () => [],
})

const emits = defineEmits<{
  (e: 'update:showBackground', val: boolean): void
  (e: 'update:showModel', val: boolean): void
  (e: 'applyPreset', preset: 'mini' | 'medium' | 'large' | 'full'): void
  (e: 'applyAlignment', alignment: string): void
  (e: 'applyFraming', preset: 'full' | 'bust' | 'face'): void
  (e: 'hideStage'): void
  (e: 'selectMonitor', monitorId: number): void
}>()

const radialMenuOpen = ref(false)
let pointerDownPos = { x: 0, y: 0 }

function onStagePointerDown(e: PointerEvent) {
  pointerDownPos = { x: e.clientX, y: e.clientY }
}

function onStageContextMenu(e: MouseEvent) {
  if (!props.radialMenuEnabled)
    return
  const dist = Math.hypot(e.clientX - pointerDownPos.x, e.clientY - pointerDownPos.y)
  if (dist > 8)
    return
  e.preventDefault()
  e.stopPropagation()
  radialMenuOpen.value = !radialMenuOpen.value
}

defineExpose({
  radialMenuOpen,
})
</script>

<template>
  <div
    class="relative h-full w-full"
    @pointerdown="onStagePointerDown"
    @contextmenu="onStageContextMenu"
  >
    <!-- Head-Tethered Radial Menu — Shot (framing) presets are VRM-calibrated -->
    <HeadTetheredRadialMenu
      v-if="radialMenuEnabled"
      v-model:open="radialMenuOpen"
      :scene-ref="sceneRef"
      :stage-model-renderer="stageModelRenderer"
      :show-background="showBackground"
      :show-model="showModel"
      :monitor-count="monitorCount"
      :active-monitor="activeMonitor"
      :displays="props.displays"
      @update:show-background="(val) => emits('update:showBackground', val)"
      @update:show-model="(val) => emits('update:showModel', val)"
      @apply-preset="(preset) => emits('applyPreset', preset)"
      @apply-alignment="(alignment) => emits('applyAlignment', alignment)"
      @apply-framing="(preset) => emits('applyFraming', preset)"
      @hide-stage="() => emits('hideStage')"
      @select-monitor="(id) => emits('selectMonitor', id)"
    />
  </div>
</template>
