import type { MaybeRefOrGetter } from 'vue'

import { errorMessageFrom } from '@moeru/std'
import { onScopeDispose, toValue, watch } from 'vue'

import { useHostGlobalShortcuts } from '../host-context/global-shortcuts'

// NOTE: `useHostGlobalShortcuts` is not re-exported from
// `@proj-airi/stage-host-context` (the host-context `index.ts`, owned by
// another crew) yet, so this imports it by relative path. Prefer the package
// import once the re-export lands.

/**
 * Calls `onEscape` when the user presses Escape in any app, while `active` is true.
 *
 * The binding uses the host global-shortcut driver, which observes keys without consuming them. The focused app still receives
 * its Escape, and AIRI reacts to the same press. A global Electron accelerator would take Escape away from every other app.
 * The binding exists only while `active` is true, so Escape costs nothing when AIRI shows nothing.
 *
 * Without the macOS Accessibility permission, or on native Wayland, registration fails and nothing happens.
 * The caller keeps its own window `keydown` handler for that case.
 *
 * @param id Stable binding ID. Each window that calls this needs its own ID, because the host process sends every
 *   trigger to every registered window.
 */
export function useGlobalEscape(id: string, active: MaybeRefOrGetter<boolean>, onEscape: () => void) {
  const { register, unregister, onTriggered } = useHostGlobalShortcuts()
  let disposed = false
  /** Registration changes run in order. Two concurrent registrations for one ID would fail with `duplicate-id`. */
  let pending = Promise.resolve()

  async function apply() {
    // A reloaded renderer can leave its earlier binding in the host process. Removing it first makes registration idempotent.
    await unregister(id)
    if (disposed || !toValue(active))
      return
    const result = await register({ id, accelerator: { modifiers: [], key: 'Escape' }, scope: 'global', receiveKeyUps: true, description: 'Dismiss voice input' })
    if (!result.ok)
      throw new Error(`[global-escape] Registration of "${id}" failed: ${result.reason}`)
  }

  function schedule() {
    pending = pending.then(apply).catch((error) => {
      console.error(`[global-escape] Registration of "${id}" failed:`, errorMessageFrom(error))
    })
  }

  watch(() => toValue(active), schedule, { immediate: true })

  const stopTrigger = onTriggered((body) => {
    // Other IDs belong to other features. The key up of this binding carries no action.
    if (body?.id === id && body.phase === 'down')
      onEscape()
  })

  onScopeDispose(() => {
    disposed = true
    stopTrigger()
    schedule()
  })
}
