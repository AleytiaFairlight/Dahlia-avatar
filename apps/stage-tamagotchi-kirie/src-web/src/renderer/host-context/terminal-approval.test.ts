import { beforeEach, describe, expect, it, vi } from 'vitest'

import { useHostTerminalApproval } from './terminal-approval'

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

describe('kirie host terminal approval', () => {
  beforeEach(() => {
    invoke.mockReset().mockResolvedValue(undefined)
  })

  it('opens the approval window and reports decisions on the base channel ids', async () => {
    const approval = useHostTerminalApproval()

    await approval.openWindow({ id: 'action-1', route: '/terminal-approval', type: 'terminal-approval' })
    await approval.pageMounted('action-1')
    await approval.pageUnmounted('action-1')
    await approval.decide('action-1', 'confirm')

    expect(invoke).toHaveBeenNthCalledWith(1, 'eventa:invoke:open:electron:windows:terminal-approval-send', { id: 'action-1', route: '/terminal-approval', type: 'terminal-approval' })
    expect(invoke).toHaveBeenNthCalledWith(2, 'eventa:invoke:page-mounted:electron:windows:terminal-approval-send', { id: 'action-1' })
    expect(invoke).toHaveBeenNthCalledWith(3, 'eventa:invoke:page-unmounted:electron:windows:terminal-approval-send', { id: 'action-1' })
    expect(invoke).toHaveBeenNthCalledWith(4, 'eventa:invoke:action:electron:windows:terminal-approval-send', { id: 'action-1', action: 'confirm' })
  })

  it('mounts without an id when the host owns the pending request', async () => {
    await useHostTerminalApproval().pageMounted()

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:page-mounted:electron:windows:terminal-approval-send', {})
  })
})
