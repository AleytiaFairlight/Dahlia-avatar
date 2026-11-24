import { beforeEach, describe, expect, it, vi } from 'vitest'

import { useHostAppInfo } from './app-info'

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

describe('kirie host app info', () => {
  beforeEach(() => {
    invoke.mockReset().mockResolvedValue(undefined)
  })

  it('reads identity and toggles on the base channel ids', async () => {
    const app = useHostAppInfo()

    await app.getVersion()
    await app.isWayland()
    await app.appIconGet()
    await app.appIconSet(true)
    await app.errorReportingSet(false)

    expect(invoke).toHaveBeenNthCalledWith(1, 'eventa:invoke:electron:app:get-version-send', {})
    expect(invoke).toHaveBeenNthCalledWith(2, 'eventa:invoke:electron:app:is-wayland-send', {})
    expect(invoke).toHaveBeenNthCalledWith(3, 'eventa:invoke:electron:app-icon:get-send', {})
    expect(invoke).toHaveBeenNthCalledWith(4, 'eventa:invoke:electron:app-icon:set-send', true)
    expect(invoke).toHaveBeenNthCalledWith(5, 'eventa:invoke:electron:error-reporting:set-send', false)
  })
})
