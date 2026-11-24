import { beforeEach, describe, expect, it, vi } from 'vitest'

import { useHostDesktopOverlay } from './desktop-overlay'

const invoke = vi.hoisted(() => vi.fn())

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
    context: {},
  }),
}))

describe('kirie host desktop overlay', () => {
  beforeEach(() => {
    invoke.mockReset().mockResolvedValue({ state: 'ready' })
  })

  it('reads the overlay readiness from the host', async () => {
    await expect(useHostDesktopOverlay()()).resolves.toEqual({ state: 'ready' })

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:electron:windows:desktop-overlay:get-readiness-send', {})
  })
})
