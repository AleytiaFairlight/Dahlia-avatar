import { beforeEach, describe, expect, it, vi } from 'vitest'

import { captionIsFollowingWindowChanged } from '../../shared/eventa'
import { useHostCaption } from './caption'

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

describe('kirie host caption', () => {
  beforeEach(() => {
    invoke.mockReset().mockResolvedValue(true)
    listeners.clear()
  })

  it('reads the follow state from the host', async () => {
    await expect(useHostCaption().getIsFollowingWindow()).resolves.toBe(true)

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:electron:windows:caption-overlay:get-is-following-window-send', {})
  })

  it('follows host follow-state changes', () => {
    const listener = vi.fn()
    const stop = useHostCaption().onIsFollowingWindowChanged(listener)

    listeners.get(captionIsFollowingWindowChanged)?.({ body: false })
    listeners.get(captionIsFollowingWindowChanged)?.({})

    expect(listener).toHaveBeenCalledTimes(1)
    expect(listener).toHaveBeenCalledWith(false)

    stop()
    expect(listeners.has(captionIsFollowingWindowChanged)).toBe(false)
  })
})
