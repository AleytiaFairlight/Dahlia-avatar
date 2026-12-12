import { beforeEach, describe, expect, it, vi } from 'vitest'

import { useHostApprovalGrants } from './session-approval'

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

describe('kirie host session approval grants', () => {
  beforeEach(() => {
    invoke.mockReset()
  })

  it('reads both lanes and maps the host records to the chat menu shapes', async () => {
    invoke.mockImplementation(async (_id: string, payload: { lane: string }) => payload.lane === 'terminal'
      ? { ok: true, mode: 'auto', expiresAt: 1_700_000_100_000, workspaceRoot: '/home/user/project', appName: null }
      : { ok: false, mode: 'ask', expiresAt: null, workspaceRoot: null, appName: null })

    const grants = await useHostApprovalGrants().read('session-1')

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:terminal-approval:session-grant-details-send', { sessionId: 'session-1', lane: 'terminal' })
    expect(invoke).toHaveBeenCalledWith('eventa:invoke:terminal-approval:session-grant-details-send', { sessionId: 'session-1', lane: 'computer_use' })
    expect(grants).toEqual({
      terminal: { mode: 'auto', expiresAt: 1_700_000_100_000, workspaceRoot: '/home/user/project' },
      computer_use: { mode: 'ask' },
    })
  })

  it('maps a preview record to its scope and token, and a refusal to its reason', async () => {
    const grants = useHostApprovalGrants()
    invoke.mockResolvedValueOnce({ ok: true, token: 'token-1', workspaceRoot: '/home/user/project', appName: null, unavailableReason: null })
    invoke.mockResolvedValueOnce({ ok: false, token: null, workspaceRoot: null, appName: null, unavailableReason: 'workspace_unavailable' })
    invoke.mockResolvedValueOnce({ ok: false, token: null, workspaceRoot: null, appName: null, unavailableReason: null })

    await expect(grants.preview('session-1', 'terminal', 'auto')).resolves.toEqual({ scope: { workspaceRoot: '/home/user/project' }, token: 'token-1' })
    await expect(grants.preview('session-1', 'terminal', 'auto')).resolves.toEqual({ refusal: 'workspace_unavailable' })
    await expect(grants.preview('session-1', 'terminal', 'auto')).resolves.toBeUndefined()
    expect(invoke).toHaveBeenNthCalledWith(1, 'eventa:invoke:terminal-approval:session-grant-preview-send', { sessionId: 'session-1', lane: 'terminal', mode: 'auto' })
  })

  it('forwards the consent token with a grant and reads refusals back', async () => {
    const grants = useHostApprovalGrants()
    invoke.mockResolvedValueOnce({ ok: true, mode: 'full', unavailableReason: null })
    invoke.mockResolvedValueOnce({ ok: false, mode: null, unavailableReason: 'consent_stale' })

    await expect(grants.grant('session-1', 'computer_use', 'full', 'token-1')).resolves.toBeUndefined()
    await expect(grants.grant('session-1', 'computer_use', 'auto', 'token-2')).resolves.toBe('consent_stale')
    expect(invoke).toHaveBeenNthCalledWith(1, 'eventa:invoke:terminal-approval:session-grant-send', { sessionId: 'session-1', lane: 'computer_use', mode: 'full', token: 'token-1' })
    expect(invoke).toHaveBeenNthCalledWith(2, 'eventa:invoke:terminal-approval:session-grant-send', { sessionId: 'session-1', lane: 'computer_use', mode: 'auto', token: 'token-2' })
  })
})
