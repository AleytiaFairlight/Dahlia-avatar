// Terminal-approval window bridge (Electron `windows/terminal-approval`
// request-window lifecycle). The Kirie host answers these from its
// terminal-approval window host (`kirie-terminal-approval-window.cs`); ids
// keep the Electron names. Follows the `controls-menu.ts` owner module
// pattern: the opener side invokes, the page side reports.

import type { RequestWindowPending } from '../../shared/eventa/terminal-approval'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { terminalApprovalWindow } from '../../shared/eventa/terminal-approval'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieOpenWindow = kirieInvoke<boolean, { id?: string, route: string, type?: string, payload?: Record<string, unknown> }>(terminalApprovalWindow.openWindow.sendEvent.id)
const kirieWindowAction = kirieInvoke<EmptyPayload, { id: string, action: 'confirm' | 'cancel' | 'close' }>(terminalApprovalWindow.windowAction.sendEvent.id)
const kiriePageMounted = kirieInvoke<RequestWindowPending | undefined, { id?: string }>(terminalApprovalWindow.pageMounted.sendEvent.id)
const kiriePageUnmounted = kirieInvoke<EmptyPayload, { id?: string }>(terminalApprovalWindow.pageUnmounted.sendEvent.id)

export type TerminalApprovalDecision = 'confirm' | 'cancel' | 'close'

export interface TerminalApprovalOpenRequest {
  id?: string
  route: string
  /** The host only presents `terminal-approval` payloads, like the notice host. */
  type?: string
  payload?: Record<string, unknown>
}

export interface HostTerminalApproval {
  /** Asks the host to open the approval window. Resolves `false` when it cannot show. */
  openWindow: (request: TerminalApprovalOpenRequest) => Promise<boolean>
  /** Approval page: takes the pending approval once it mounts. */
  pageMounted: (id?: string) => Promise<RequestWindowPending | undefined>
  /** Approval page: reports it unmounted. */
  pageUnmounted: (id?: string) => Promise<void>
  /** Reports the decision for an action id. `confirm`/`cancel` come from the page buttons. */
  decide: (id: string, action: TerminalApprovalDecision) => Promise<void>
}

export function useHostTerminalApproval(): HostTerminalApproval {
  const host = initializeHostContext()
  const openWindow = defineInvoke(host.context, kirieOpenWindow)
  const windowAction = defineInvoke(host.context, kirieWindowAction)
  const pageMounted = defineInvoke(host.context, kiriePageMounted)
  const pageUnmounted = defineInvoke(host.context, kiriePageUnmounted)

  return {
    openWindow: request => openWindow(request),
    pageMounted: id => pageMounted(id === undefined ? {} : { id }),
    pageUnmounted: async (id) => {
      await pageUnmounted(id === undefined ? {} : { id })
    },
    decide: async (id, action) => {
      await windowAction({ id, action })
    },
  }
}
