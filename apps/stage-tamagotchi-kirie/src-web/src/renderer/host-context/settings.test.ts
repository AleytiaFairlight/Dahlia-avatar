import { beforeEach, describe, expect, it, vi } from 'vitest'

import { electronOpenSettings, electronSettingsNavigate } from '../../shared/eventa'
import { useHostSettings } from './settings'

const invoke = vi.hoisted(() => vi.fn())
const listeners = vi.hoisted(() => new Map<object, (event: { body?: unknown }) => void>())

vi.mock('@moeru/eventa', async (importOriginal) => {
  const original = await importOriginal<typeof import('@moeru/eventa')>()
  return {
    ...original,
    defineInvoke: (_context: unknown, event: { sendEvent: { id: string } }) => {
      return (...args: unknown[]) => invoke(event.sendEvent.id, ...args)
    },
  }
})

vi.mock('./owner', () => ({
  initializeHostContext: () => ({
    context: {
      on: (event: object, listener: (event: { body?: unknown }) => void) => {
        listeners.set(event, listener)
        return () => listeners.delete(event)
      },
    },
  }),
}))

describe('kirie host settings', () => {
  beforeEach(() => {
    invoke.mockReset().mockResolvedValue(undefined)
    listeners.clear()
  })

  it('opens the settings window without a route by default', async () => {
    await useHostSettings().open()

    expect(invoke).toHaveBeenCalledOnce()
    expect(invoke).toHaveBeenCalledWith('eventa:invoke:electron:windows:settings:open-send', {})
  })

  it('opens the settings window at a route', async () => {
    await useHostSettings().open('system/developer')

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:electron:windows:settings:open-send', { route: 'system/developer' })
  })

  it('follows host navigation requests', () => {
    const listener = vi.fn()
    useHostSettings().onNavigate(listener)

    listeners.get(electronSettingsNavigate)?.({ body: { route: 'system/developer' } })
    listeners.get(electronSettingsNavigate)?.({})

    expect(listener).toHaveBeenCalledTimes(1)
    expect(listener).toHaveBeenCalledWith('system/developer')
    expect(electronOpenSettings.sendEvent.id).toBe('eventa:invoke:electron:windows:settings:open-send')
  })
})
