<script setup lang="ts">
import type { ResizeEdge } from '@gd-kirie/platform'

import { electron } from '@proj-airi/electron-eventa'
import { useHostEventaInvoke } from '@proj-airi/stage-host-context'
import { useAsyncState } from '@vueuse/core'

import { useHostWindowResize } from '../host-context/window-actions'

// NOTE: `useHostWindowResize` is not re-exported from
// `@proj-airi/stage-host-context` (the host-context `index.ts`, owned by
// another crew) yet, so this imports it by relative path. Prefer the package
// import once the re-export lands.

const getIsWindows = useHostEventaInvoke(electron.app.isWindows)
const beginResize = useHostWindowResize()
const { state: isWindows } = useAsyncState(() => getIsWindows(), false)

const edges: { handle: string, edge: ResizeEdge }[] = [
  { handle: 'n', edge: 'top' },
  { handle: 's', edge: 'bottom' },
  { handle: 'e', edge: 'right' },
  { handle: 'w', edge: 'left' },
  { handle: 'ne', edge: 'top-right' },
  { handle: 'nw', edge: 'top-left' },
  { handle: 'se', edge: 'bottom-right' },
  { handle: 'sw', edge: 'bottom-left' },
]

// The frameless window has no system resize border on Windows, so the page
// draws its own handles. The native gesture follows the pointer outside the
// window too, and the window manager keeps the window on a display.
function handleResizeStart(edge: ResizeEdge) {
  void beginResize(edge).catch(error => console.error('[ResizeHandler] Failed to begin resizing the window:', error))
}
</script>

<template>
  <div v-if="isWindows" class="resize-handles">
    <div
      v-for="{ handle, edge } in edges"
      :key="handle"
      :class="['handle', handle]"
      @mousedown="handleResizeStart(edge)"
    />
  </div>
</template>

<style scoped>
.resize-handles {
  position: fixed;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  pointer-events: none;
  z-index: 9999;
}

.handle {
  position: absolute;
  pointer-events: auto;
}

.handle.n { top: 0; left: 5px; right: 5px; height: 5px; cursor: n-resize; }
.handle.s { bottom: 0; left: 5px; right: 5px; height: 5px; cursor: s-resize; }
.handle.e { top: 5px; bottom: 5px; right: 0; width: 5px; cursor: e-resize; }
.handle.w { top: 5px; bottom: 5px; left: 0; width: 5px; cursor: w-resize; }

.handle.nw { top: 0; left: 0; width: 10px; height: 10px; cursor: nw-resize; }
.handle.ne { top: 0; right: 0; width: 10px; height: 10px; cursor: ne-resize; }
.handle.sw { bottom: 0; left: 0; width: 10px; height: 10px; cursor: sw-resize; }
.handle.se { bottom: 0; right: 0; width: 10px; height: 10px; cursor: se-resize; }
</style>
