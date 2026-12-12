// Host approvals bridge (Electron `use-host-approval-channel.ts` in
// stage-tamagotchi, which hears and answers the host-approval channels over
// Electron Eventa). The Kirie computer-use host answers the same channels
// from `ComputerUseEvents`, but one view record carries both kinds (the
// unused side stays null and the adapter drops it), so this module
// translates each record to the Electron `TerminalApprovalView` union the
// chat cards read. Follows the `terminal-approval.ts` module pattern:
// `kirieInvoke` re-wraps each invoke from its `-send` wire id.

import type { TerminalApprovalView } from '../../shared/eventa/terminal-approval'
import type { HostApprovalChannel } from '../libs/host-approvals'

import { defineEventa, defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import {
  hostApprovalDecide,
  hostApprovalList,
  hostApprovalPresented,
  hostApprovalReveal,
  hostApprovalSettled,
} from '../../shared/eventa/terminal-approval'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

type TerminalApproval = Extract<TerminalApprovalView, { kind: 'terminal' }>
type ConfirmationApproval = Extract<TerminalApprovalView, { kind: 'confirmation' }>

/** One host-approval view record from the computer-use host. */
interface HostApprovalViewWire {
  kind: string
  actionId: string
  expiresAt?: number | null
  serverName?: string | null
  snapshot?: TerminalApproval['snapshot'] | null
  submission?: TerminalApproval['submission'] | null
  summary?: string | null
  sessionId?: string | null
  turnId?: string | null
  toolCallId?: string | null
  toolName?: string | null
}

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieList = kirieInvoke<HostApprovalViewWire[], EmptyPayload>(hostApprovalList.sendEvent.id)
const kirieDecide = kirieInvoke<EmptyPayload, { actionId: string, approved: boolean }>(hostApprovalDecide.sendEvent.id)
const kiriePresented = defineEventa<HostApprovalViewWire>(hostApprovalPresented.id)

/** One host-approval record as the Electron view union the chat cards read. */
export function hostApprovalViewOf(wire: HostApprovalViewWire): TerminalApprovalView {
  if (wire.kind === 'terminal') {
    const view: TerminalApproval = {
      kind: 'terminal',
      actionId: wire.actionId,
      expiresAt: wire.expiresAt!,
      serverName: wire.serverName!,
      submission: wire.submission!,
      snapshot: wire.snapshot!,
    }
    return view
  }
  const view: ConfirmationApproval = {
    kind: 'confirmation',
    actionId: wire.actionId,
    summary: wire.summary ?? '',
    sessionId: wire.sessionId ?? '',
    ...(wire.turnId ? { turnId: wire.turnId } : {}),
    ...(wire.toolCallId ? { toolCallId: wire.toolCallId } : {}),
    ...(wire.serverName ? { serverName: wire.serverName } : {}),
    ...(wire.toolName ? { toolName: wire.toolName } : {}),
  }
  return view
}

export function useHostApprovalChannel(): HostApprovalChannel {
  const host = initializeHostContext()
  const listApprovals = defineInvoke(host.context, kirieList)
  const decideApproval = defineInvoke(host.context, kirieDecide)

  return {
    list: async () => (await listApprovals({})).map(hostApprovalViewOf),
    decide: async decision => void (await decideApproval(decision)),
    subscribe(handlers) {
      const stops = [
        host.context.on(kiriePresented, ({ body }) => body && handlers.presented(hostApprovalViewOf(body))),
        host.context.on(hostApprovalSettled, ({ body }) => body && handlers.settled(body.actionId, body.outcome)),
        host.context.on(hostApprovalReveal, ({ body }) => body && handlers.reveal(body.actionId)),
      ]
      return () => stops.forEach(stop => stop())
    },
  }
}
