import { describe, expect, it } from 'vitest'

import * as v from 'valibot'

import {
  autoApprovalReview,
  hostApprovalDecide,
  hostApprovalList,
  hostApprovalPresented,
  hostApprovalReveal,
  hostApprovalSettled,
  sessionApprovalGrant,
  sessionApprovalGrantDetails,
  sessionApprovalGrantPreview,
  terminalApprovalViewSchema,
  terminalApprovalWindow,
  terminalOutcomeNotice,
} from './terminal-approval'

const snapshot = {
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
}

const submission = {
  sessionId: 'session-1',
  turnId: 'turn-1',
  text: 'run git status',
  senderWebContentsId: 7,
}

describe('terminal-approval contracts', () => {
  it('keeps the Electron channel ids', () => {
    expect(terminalApprovalWindow.openWindow.sendEvent.id).toBe('eventa:invoke:open:electron:windows:terminal-approval-send')
    expect(terminalApprovalWindow.windowAction.sendEvent.id).toBe('eventa:invoke:action:electron:windows:terminal-approval-send')
    expect(terminalApprovalWindow.pageMounted.sendEvent.id).toBe('eventa:invoke:page-mounted:electron:windows:terminal-approval-send')
    expect(terminalApprovalWindow.pageUnmounted.sendEvent.id).toBe('eventa:invoke:page-unmounted:electron:windows:terminal-approval-send')
    expect(sessionApprovalGrant.sendEvent.id).toBe('eventa:invoke:terminal-approval:session-grant-send')
    expect(sessionApprovalGrantPreview.sendEvent.id).toBe('eventa:invoke:terminal-approval:session-grant-preview-send')
    expect(sessionApprovalGrantDetails.sendEvent.id).toBe('eventa:invoke:terminal-approval:session-grant-details-send')
    expect(hostApprovalList.sendEvent.id).toBe('eventa:invoke:host-approval:list-send')
    expect(hostApprovalDecide.sendEvent.id).toBe('eventa:invoke:host-approval:decide-send')
    expect(hostApprovalPresented.id).toBe('eventa:event:host-approval:presented')
    expect(hostApprovalSettled.id).toBe('eventa:event:host-approval:settled')
    expect(hostApprovalReveal.id).toBe('eventa:event:host-approval:reveal')
    expect(autoApprovalReview.sendEvent.id).toBe('eventa:invoke:terminal-approval:auto-review-send')
    expect(terminalOutcomeNotice.sendEvent.id).toBe('eventa:invoke:terminal-approval:outcome-notice-send')
  })

  it('parses a terminal approval view for the approval page', () => {
    const view = v.parse(terminalApprovalViewSchema, {
      kind: 'terminal',
      actionId: 'action-1',
      expiresAt: 1_700_000_000_000,
      serverName: 'terminal',
      submission,
      snapshot,
    })

    expect(view.kind).toBe('terminal')
    if (view.kind === 'terminal') {
      expect(view.snapshot.command).toBe('git status')
      expect(view.submission.sessionId).toBe('session-1')
    }
  })

  it('parses a confirmation approval view for the approval card', () => {
    const view = v.parse(terminalApprovalViewSchema, {
      kind: 'confirmation',
      actionId: 'action-2',
      summary: 'The tool wants to read a file.',
      sessionId: 'session-2',
    })

    expect(view.kind).toBe('confirmation')
    if (view.kind === 'confirmation') {
      expect(view.summary).toBe('The tool wants to read a file.')
      expect(view.turnId).toBeUndefined()
    }
  })

  it('rejects a view of an unknown kind', () => {
    expect(() => v.parse(terminalApprovalViewSchema, { kind: 'popup' })).toThrow()
  })
})
