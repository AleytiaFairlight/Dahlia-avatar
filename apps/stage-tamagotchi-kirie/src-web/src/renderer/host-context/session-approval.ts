// Session approval grants bridge (Electron `use-session-approval.ts` in
// stage-tamagotchi, which invokes the grant channels directly). The Kirie
// computer-use host answers the same channels from `ComputerUseEvents`, but
// each answer is one record (`ok`, then `mode`/`token`/scope or
// `unavailableReason`) instead of Electron's unions, so this module
// translates the records back to the Electron shapes the chat menu reads.
// Follows the `terminal-approval.ts` module pattern: `kirieInvoke` re-wraps
// each channel from its `-send` wire id.

import type {
  ApprovalGrantDetails,
  ApprovalGrantMode,
  ApprovalGrantPreview,
  ApprovalGrantResult,
  ApprovalGrantScope,
  AutoGrantUnavailableReason,
  TurboLane,
} from '../../shared/eventa/terminal-approval'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import {
  sessionApprovalGrant,
  sessionApprovalGrantDetails,
  sessionApprovalGrantPreview,
} from '../../shared/eventa/terminal-approval'
import { initializeHostContext } from './owner'

/** One grant answer record from the computer-use host. */
interface GrantWireResult {
  ok: boolean
  mode?: string | null
  unavailableReason?: string | null
}

/** One grant preview record from the computer-use host. */
interface GrantPreviewWireResult {
  ok: boolean
  token?: string | null
  workspaceRoot?: string | null
  appName?: string | null
  unavailableReason?: string | null
}

/** One grant details record from the computer-use host. */
interface GrantDetailsWireResult {
  ok: boolean
  mode: string
  expiresAt?: number | null
  workspaceRoot?: string | null
  appName?: string | null
}

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieGrant = kirieInvoke<GrantWireResult, { sessionId: string, lane: TurboLane, mode: ApprovalGrantMode, token?: string }>(sessionApprovalGrant.sendEvent.id)
const kiriePreview = kirieInvoke<GrantPreviewWireResult, { sessionId: string, lane: TurboLane, mode: Exclude<ApprovalGrantMode, 'ask'> }>(sessionApprovalGrantPreview.sendEvent.id)
const kirieDetails = kirieInvoke<GrantDetailsWireResult, { sessionId: string, lane: TurboLane }>(sessionApprovalGrantDetails.sendEvent.id)

const LANES = ['terminal', 'computer_use'] as const

/** A grant answer record as the Electron union the chat menu reads. */
export function grantResultOf(wire: GrantWireResult): ApprovalGrantResult {
  if (wire.ok)
    return (wire.mode as ApprovalGrantMode | undefined) ?? false
  return wire.unavailableReason
    ? { unavailableReason: wire.unavailableReason as AutoGrantUnavailableReason }
    : false
}

/** A grant preview record as the Electron union the chat menu reads. */
export function grantPreviewOf(wire: GrantPreviewWireResult): ApprovalGrantPreview {
  if (!wire.ok) {
    return wire.unavailableReason
      ? { unavailableReason: wire.unavailableReason as AutoGrantUnavailableReason }
      : false
  }
  if (!wire.token)
    return false
  const scope: ApprovalGrantScope = {
    ...(wire.workspaceRoot ? { workspaceRoot: wire.workspaceRoot } : {}),
    ...(wire.appName ? { appName: wire.appName } : {}),
  }
  return { ...scope, token: wire.token }
}

/** A grant details record as the Electron details, or `false` when the host grants none. */
export function grantDetailsOf(wire: GrantDetailsWireResult): ApprovalGrantDetails | false {
  if (!wire.ok)
    return false
  return {
    mode: wire.mode as ApprovalGrantMode,
    ...(wire.expiresAt != null ? { expiresAt: wire.expiresAt } : {}),
    ...(wire.workspaceRoot ? { workspaceRoot: wire.workspaceRoot } : {}),
    ...(wire.appName ? { appName: wire.appName } : {}),
  }
}

export interface HostApprovalGrants {
  /** The modes of both lanes. A chat that Main does not know has Ask. */
  read: (sessionId: string) => Promise<Record<TurboLane, ApprovalGrantDetails>>
  /** Undefined when Main does not answer this window. */
  preview: (sessionId: string, lane: TurboLane, mode: Exclude<ApprovalGrantMode, 'ask'>) => Promise<{ scope: ApprovalGrantScope, token: string } | { refusal: AutoGrantUnavailableReason } | undefined>
  grant: (sessionId: string, lane: TurboLane, mode: ApprovalGrantMode, token?: string) => Promise<AutoGrantUnavailableReason | undefined>
}

export function useHostApprovalGrants(): HostApprovalGrants {
  const host = initializeHostContext()
  const sendGrant = defineInvoke(host.context, kirieGrant)
  const readPreview = defineInvoke(host.context, kiriePreview)
  const readDetails = defineInvoke(host.context, kirieDetails)

  return {
    async read(sessionId) {
      const [terminal, computerUse] = await Promise.all(LANES.map(async (lane) => {
        const details = grantDetailsOf(await readDetails({ sessionId, lane }))
        return details || { mode: 'ask' as const }
      }))
      return { terminal, computer_use: computerUse }
    },
    async preview(sessionId, lane, mode) {
      const result = grantPreviewOf(await readPreview({ sessionId, lane, mode }))
      if (result === false)
        return undefined
      if ('unavailableReason' in result)
        return { refusal: result.unavailableReason }
      const { token, ...scope } = result
      return { scope, token }
    },
    async grant(sessionId, lane, mode, token) {
      const result = grantResultOf(await sendGrant({ sessionId, lane, mode, ...(token ? { token } : {}) }))
      return typeof result === 'object' && 'unavailableReason' in result ? result.unavailableReason : undefined
    },
  }
}
