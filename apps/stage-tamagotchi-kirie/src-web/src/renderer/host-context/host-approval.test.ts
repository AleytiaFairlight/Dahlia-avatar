import { beforeEach, describe, expect, it, vi } from 'vitest'

import { useHostApprovalChannel } from './host-approval'

const invoke = vi.hoisted(() => vi.fn())
const handlers = vi.hoisted(() => new Map<string, (event: { body: never }) => void>())
const stops = vi.hoisted(() => [] as string[])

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
      on: (event: { id: string }, handler: (event: { body: never }) => void) => {
        handlers.set(event.id, handler)
        return () => stops.push(event.id)
      },
    },
  }),
}))

const terminalWire = {
  kind: 'terminal',
  actionId: 'action-1',
  expiresAt: 1_700_000_000_000,
  serverName: 'terminal',
  snapshot: {
    protocol: 'airi-terminal-approval/1',
    preparedId: 'prepared-1',
    requestId: 'request-1',
    toolCallId: 'call-1',
    command: 'git status',
    shell: '/bin/sh',
    argv: ['git', 'status'],
    effectiveCwd: '/home/user/project',
    cwdSource: 'argument',
    timeoutMs: 30_000,
    executorPid: 42,
    executorPlatform: 'linux',
    executorCwd: '/home/user/project',
    detached: false,
    windowsHide: false,
  },
  submission: {
    sessionId: 'session-1',
    turnId: 'turn-1',
    text: 'run git status',
    senderWebContentsId: 7,
  },
  summary: null,
  sessionId: null,
  turnId: null,
  toolCallId: null,
  toolName: null,
}

const confirmationWire = {
  kind: 'confirmation',
  actionId: 'action-2',
  expiresAt: null,
  serverName: 'computer-use',
  snapshot: null,
  submission: null,
  summary: 'Open the settings app?',
  sessionId: 'session-2',
  turnId: 'turn-2',
  toolCallId: 'call-2',
  toolName: null,
}

describe('kirie host approvals', () => {
  beforeEach(() => {
    invoke.mockReset()
    handlers.clear()
    stops.length = 0
  })

  it('lists the waiting actions and maps each record to its view kind', async () => {
    invoke.mockResolvedValue([terminalWire, confirmationWire])

    const views = await useHostApprovalChannel().list()

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:host-approval:list-send', {})
    expect(views).toHaveLength(2)
    const [terminal, confirmation] = views
    expect(terminal?.kind).toBe('terminal')
    if (terminal?.kind === 'terminal') {
      expect(terminal.snapshot.command).toBe('git status')
      expect(terminal.submission.sessionId).toBe('session-1')
    }
    expect(confirmation).toEqual({
      kind: 'confirmation',
      actionId: 'action-2',
      summary: 'Open the settings app?',
      sessionId: 'session-2',
      turnId: 'turn-2',
      toolCallId: 'call-2',
      serverName: 'computer-use',
    })
  })

  it('sends a decision on the decide channel', async () => {
    invoke.mockResolvedValue({})

    await useHostApprovalChannel().decide({ actionId: 'action-1', approved: true })

    expect(invoke).toHaveBeenCalledWith('eventa:invoke:host-approval:decide-send', { actionId: 'action-1', approved: true })
  })

  it('forwards presented, settled and reveal events to the subscribers', () => {
    const presented = vi.fn()
    const settled = vi.fn()
    const reveal = vi.fn()
    const stop = useHostApprovalChannel().subscribe({ presented, settled, reveal })

    handlers.get('eventa:event:host-approval:presented')?.({ body: confirmationWire as never })
    handlers.get('eventa:event:host-approval:settled')?.({ body: { actionId: 'action-2', outcome: 'approved' } as never })
    handlers.get('eventa:event:host-approval:reveal')?.({ body: { actionId: 'action-2' } as never })

    expect(presented).toHaveBeenCalledWith(expect.objectContaining({ kind: 'confirmation', actionId: 'action-2', summary: 'Open the settings app?' }))
    expect(settled).toHaveBeenCalledWith('action-2', 'approved')
    expect(reveal).toHaveBeenCalledWith('action-2')

    stop()
    expect(stops).toEqual([
      'eventa:event:host-approval:presented',
      'eventa:event:host-approval:settled',
      'eventa:event:host-approval:reveal',
    ])
  })
})
