import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ref } from 'vue'

vi.mock('@proj-airi/stage-host-context', () => ({
  useHostRelativeMouse: () => ({ x: ref(320), y: ref(240) }),
}))

describe('useWindowStore', async () => {
  const { useWindowStore } = await import('./window')

  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('exposes the window size, its center, and the host pointer for the avatar gaze', () => {
    const store = useWindowStore()

    expect(store.width).toBe(window.innerWidth)
    expect(store.height).toBe(window.innerHeight)
    expect(store.centerPos).toEqual({ x: window.innerWidth / 2, y: window.innerHeight / 2 })
    expect(store.lookAtX).toBe(320)
    expect(store.lookAtY).toBe(240)
  })
})
