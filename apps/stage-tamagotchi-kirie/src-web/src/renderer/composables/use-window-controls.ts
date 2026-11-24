import type { ElectronWindowControlsState } from '../../shared/eventa'

import { errorMessageFrom } from '@moeru/std'
import { createSharedComposable } from '@vueuse/core'
import { computed, onScopeDispose, shallowRef } from 'vue'

import { useHostWindowChrome } from '../host-context/window-chrome'

// NOTE: `useHostWindowChrome` is not re-exported from
// `@proj-airi/stage-host-context` (the host-context `index.ts`, owned by
// another crew) yet, so this imports it by relative path. Prefer the package
// import once the re-export lands.

/**
 * Reads and drives this window's buttons for the self-drawn title bar.
 *
 * The host owns the state. `state` stays undefined until the first answer arrives,
 * so nothing draws a button that the window does not have. Later changes arrive as events.
 * One renderer serves one window, so all callers share one listener.
 */
export const useWindowControls = createSharedComposable(() => {
  const chrome = useHostWindowChrome()
  const state = shallowRef<ElectronWindowControlsState>()

  const stopStateChanged = chrome.onControlsStateChanged((next) => {
    state.value = next
  })
  onScopeDispose(() => stopStateChanged())

  chrome.getControlsState()
    .then((snapshot) => {
      state.value = snapshot
    })
    .catch((error) => {
      console.warn('[WindowControls] Failed to read the window controls state:', errorMessageFrom(error))
    })

  return {
    state,
    /** The macOS traffic lights sit over the page, except in fullscreen where the system hides them. */
    reservesSystemControls: computed(() => state.value?.systemControls === true && !state.value.fullscreen),
    minimize: () => chrome.minimize(),
    toggleMaximize: () => chrome.toggleMaximize(),
    close: () => chrome.close(),
    /** Centers the macOS traffic lights on a title bar that is not 44px high. Without `centerY`, it restores them. */
    centerSystemControls: (centerY?: number) => chrome.centerSystemControls(centerY),
  }
})
