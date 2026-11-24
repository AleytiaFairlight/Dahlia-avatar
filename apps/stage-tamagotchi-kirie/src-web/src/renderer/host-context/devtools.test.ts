import { beforeEach, describe, expect, it, vi } from 'vitest'

import { useHostDevtools } from './devtools'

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

describe('kirie host devtools', () => {
  beforeEach(() => {
    invoke.mockReset().mockResolvedValue(undefined)
  })

  it('opens the main window developer tools', async () => {
    await useHostDevtools().openMainDevtools()

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:electron:windows:main:devtools:open-send', {})
  })

  it('opens a keyed developer tools window', async () => {
    await useHostDevtools().openDevtoolsWindow({ key: 'io-tracer', route: 'io-tracer', width: 900 })

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:electron:windows:devtools:open-send', { key: 'io-tracer', route: 'io-tracer', width: 900 })
  })

  it('opens the settings developer tools', async () => {
    await useHostDevtools().openSettingsDevtools()

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:electron:windows:settings:devtools:open-send', {})
  })
})
