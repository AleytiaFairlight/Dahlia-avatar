import { beforeEach, describe, expect, it, vi } from 'vitest'
import { effectScope, ref } from 'vue'

import { useGlobalEscape } from './use-global-escape'

const mocks = vi.hoisted(() => ({
  register: vi.fn(async () => ({ id: 'escape', ok: true as const })),
  unregister: vi.fn(async () => {}),
  listeners: new Set<(body?: { id: string, phase: string }) => void>(),
}))

// The host owns global shortcuts. The double records registrations and
// delivers triggers, so the test controls what the user presses.
vi.mock('../host-context/global-shortcuts', () => ({
  useHostGlobalShortcuts: () => ({
    register: mocks.register,
    unregister: mocks.unregister,
    onTriggered: (listener: (body?: { id: string, phase: string }) => void) => {
      mocks.listeners.add(listener)
      return () => mocks.listeners.delete(listener)
    },
  }),
}))

function trigger(id: string, phase: string) {
  for (const listener of mocks.listeners)
    listener({ id, phase })
}

describe('useGlobalEscape', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    mocks.listeners.clear()
    mocks.register.mockResolvedValue({ id: 'escape', ok: true as const })
  })

  it('registers an Escape binding while active and calls back on its key down', async () => {
    const active = ref(true)
    const onEscape = vi.fn()
    effectScope().run(() => useGlobalEscape('voice-inlay-dismiss', active, onEscape))
    await vi.waitFor(() => expect(mocks.register).toHaveBeenCalled())

    expect(mocks.register).toHaveBeenCalledWith(expect.objectContaining({
      id: 'voice-inlay-dismiss',
      accelerator: { modifiers: [], key: 'Escape' },
    }))
    trigger('voice-inlay-dismiss', 'down')
    expect(onEscape).toHaveBeenCalledOnce()
  })

  it('ignores the key up and the bindings of other features', async () => {
    const onEscape = vi.fn()
    effectScope().run(() => useGlobalEscape('voice-inlay-dismiss', ref(true), onEscape))
    await vi.waitFor(() => expect(mocks.register).toHaveBeenCalled())

    trigger('voice-inlay-dismiss', 'up')
    trigger('other-feature', 'down')
    expect(onEscape).not.toHaveBeenCalled()
  })

  it('removes the binding while inactive', async () => {
    const active = ref(false)
    effectScope().run(() => useGlobalEscape('voice-inlay-dismiss', active, vi.fn()))
    await vi.waitFor(() => expect(mocks.unregister).toHaveBeenCalled())

    expect(mocks.register).not.toHaveBeenCalled()
  })
})
