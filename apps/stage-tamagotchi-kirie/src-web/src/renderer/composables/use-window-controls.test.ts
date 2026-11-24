import { beforeEach, describe, expect, it, vi } from 'vitest'
import { effectScope } from 'vue'

import { useWindowControls } from './use-window-controls'

const mocks = vi.hoisted(() => ({
  state: { systemControls: false, fullscreen: false, maximized: false, minimizable: true, maximizable: true, closable: true },
  listeners: new Set<(state: unknown) => void>(),
  minimize: vi.fn(async () => {}),
  toggleMaximize: vi.fn(async () => {}),
  close: vi.fn(async () => {}),
  centerSystemControls: vi.fn(async () => {}),
}))

// The host owns the window chrome. The double answers the state snapshot and
// delivers state changes, so the test controls what the window allows.
vi.mock('../host-context/window-chrome', () => ({
  useHostWindowChrome: () => ({
    getControlsState: vi.fn(async () => ({ ...mocks.state })),
    onControlsStateChanged: (listener: (state: unknown) => void) => {
      mocks.listeners.add(listener)
      return () => mocks.listeners.delete(listener)
    },
    minimize: mocks.minimize,
    toggleMaximize: mocks.toggleMaximize,
    close: mocks.close,
    centerSystemControls: mocks.centerSystemControls,
  }),
}))

describe('useWindowControls', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    mocks.listeners.clear()
  })

  it('reads the window buttons from the host and drives the window', async () => {
    const scope = effectScope()
    const { state, minimize, toggleMaximize, close } = scope.run(() => useWindowControls())!
    await vi.waitFor(() => expect(state.value).toBeDefined())

    expect(state.value?.minimizable).toBe(true)
    await minimize()
    await toggleMaximize()
    await close()
    expect(mocks.minimize).toHaveBeenCalledOnce()
    expect(mocks.toggleMaximize).toHaveBeenCalledOnce()
    expect(mocks.close).toHaveBeenCalledOnce()
    scope.stop()
  })

  it('follows state changes that the host reports', async () => {
    const scope = effectScope()
    const { state } = scope.run(() => useWindowControls())!
    await vi.waitFor(() => expect(state.value).toBeDefined())

    for (const listener of mocks.listeners)
      listener({ ...mocks.state, maximized: true })
    expect(state.value?.maximized).toBe(true)
    scope.stop()
  })

  it('reserves room for the traffic lights on macOS outside fullscreen', async () => {
    const scope = effectScope()
    const { state, reservesSystemControls } = scope.run(() => useWindowControls())!
    await vi.waitFor(() => expect(state.value).toBeDefined())

    for (const listener of mocks.listeners)
      listener({ ...mocks.state, systemControls: true })
    expect(reservesSystemControls.value).toBe(true)

    for (const listener of mocks.listeners)
      listener({ ...mocks.state, systemControls: true, fullscreen: true })
    expect(reservesSystemControls.value).toBe(false)
    scope.stop()
  })
})
