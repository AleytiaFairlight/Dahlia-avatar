// Terminal-approval contracts (Electron `shared/eventa/terminal-approval.ts`
// in full: chat-request plumbing, session grants, auto-review, the window
// lifecycle, and the approval view schemas). The Kirie host answers the
// window lifecycle from `kirie-terminal-approval-window.cs`, and the session
// grant from the computer-use host (`ComputerUseEvents.SessionApprovalGrant`);
// ids keep the Electron names so the ported terminal-approval page and the
// approval stores work unchanged.
//
// NOTE: `auto-review` and `outcome-notice` are renderer-invoked channels the
// Kirie host does not serve yet (the computer-use worker owns review policy
// and stores; see `computer-use-auto-review.cs`). Their channel defs, schemas,
// and the shared view types are ported anyway so W12 stores and the approval
// page compile against the same shapes; only the invokes stay deferred.

import type { ChatRequestInput } from '@proj-airi/stage-shared/chat-request'
import type { TerminalNotice } from '@proj-airi/stage-shared/terminal-approval'

import { defineInvokeEventa } from '@moeru/eventa'
import { chatRequestSchema } from '@proj-airi/stage-shared/chat-request'
import { terminalSnapshotSchema } from '@proj-airi/stage-shared/terminal-approval'

import * as v from 'valibot'

export const chatRequestRegister = defineInvokeEventa<{ requestId?: string }, ChatRequestInput>('eventa:invoke:chat-request:register')
export const chatRequestFinish = defineInvokeEventa<void, { requestId: string }>('eventa:invoke:chat-request:finish')
export const chatRequestCancel = defineInvokeEventa<void, { requestId: string }>('eventa:invoke:chat-request:cancel')
export const turboLaneSchema = v.picklist(['terminal', 'computer_use'])
export type TurboLane = v.InferOutput<typeof turboLaneSchema>
export const approvalGrantModeSchema = v.picklist(['ask', 'auto', 'full'])
export type ApprovalGrantMode = v.InferOutput<typeof approvalGrantModeSchema>
export const autoGrantUnavailableReasonSchema = v.picklist(['workspace_unavailable', 'foreground_unavailable', 'foreground_denied'])
export type AutoGrantUnavailableReason = v.InferOutput<typeof autoGrantUnavailableReasonSchema>
export type ApprovalGrantResult = ApprovalGrantMode | { unavailableReason: AutoGrantUnavailableReason } | false
export const sessionApprovalGrant = defineInvokeEventa<ApprovalGrantResult, { sessionId: string, lane: TurboLane, mode?: ApprovalGrantMode }>('eventa:invoke:terminal-approval:session-grant')
export const autoApprovalReviewClassSchema = v.picklist(['delete', 'write', 'desktop'])
export type AutoApprovalReviewClass = v.InferOutput<typeof autoApprovalReviewClassSchema>
export const autoApprovalTerminalCardSchema = v.strictObject({
  lane: v.literal('terminal'),
  cwd: v.string(),
  command: v.string(),
  reviewClass: autoApprovalReviewClassSchema,
})
export const autoApprovalComputerCardSchema = v.strictObject({
  lane: v.literal('computer_use'),
  actionKind: v.string(),
  appName: v.string(),
  windowTitle: v.string(),
  reviewClass: v.literal('desktop'),
  targetName: v.string(),
  targetCandidateId: v.string(),
  groundingSnapshotId: v.string(),
  detail: v.string(),
})
export const autoApprovalCardSchema = v.variant('lane', [autoApprovalTerminalCardSchema, autoApprovalComputerCardSchema])
export type AutoApprovalCard = v.InferOutput<typeof autoApprovalCardSchema>
export const autoApprovalReviewStageSchema = v.picklist(['fast', 'thinking'])
export type AutoApprovalReviewStage = v.InferOutput<typeof autoApprovalReviewStageSchema>
export const autoApprovalReviewReasonCodeSchema = v.picklist(['model_allow', 'model_refuse', 'parse_error', 'unavailable'])
export type AutoApprovalReviewReasonCode = v.InferOutput<typeof autoApprovalReviewReasonCodeSchema>
export const autoApprovalReviewRequestSchema = v.strictObject({
  requestId: v.optional(v.string()),
  sessionId: v.string(),
  stage: autoApprovalReviewStageSchema,
  card: autoApprovalCardSchema,
})
export type AutoApprovalReviewRequest = v.InferOutput<typeof autoApprovalReviewRequestSchema>
export const autoApprovalReviewResultSchema = v.strictObject({
  decision: v.picklist(['allow', 'refuse']),
  reasonCode: autoApprovalReviewReasonCodeSchema,
  hasUserTranscript: v.boolean(),
  detail: v.optional(v.string()),
})
export type AutoApprovalReviewResult = v.InferOutput<typeof autoApprovalReviewResultSchema>
export const autoApprovalReview = defineInvokeEventa<AutoApprovalReviewResult, AutoApprovalReviewRequest>('eventa:invoke:terminal-approval:auto-review')
export const terminalOutcomeNotice = defineInvokeEventa<{ status: 'stored' | 'suppressed', sessionId: string, messageId: string }, TerminalNotice>('eventa:invoke:terminal-approval:outcome-notice')

export type RequestWindowActionDefault = 'confirm' | 'cancel' | 'close'
export interface RequestWindowPayload {
  id?: string
  route: string
  type?: string
  payload?: Record<string, unknown>
}
export interface RequestWindowPending {
  id: string
  type?: string
  payload?: Record<string, unknown>
}

// Local copy of Electron's `createRequestWindowEventa` factory (its index
// owns the shared one; importing it here would cycle back through this
// package's index). Same ids, same shapes.
export function createRequestWindowEventa(namespace: string) {
  const prefix = (name: string) => `eventa:${name}:electron:windows:${namespace}`
  return {
    openWindow: defineInvokeEventa<boolean, RequestWindowPayload>(prefix('invoke:open')),
    windowAction: defineInvokeEventa<void, { id: string, action: RequestWindowActionDefault }>(prefix('invoke:action')),
    pageMounted: defineInvokeEventa<RequestWindowPending | undefined, { id?: string }>(prefix('invoke:page-mounted')),
    pageUnmounted: defineInvokeEventa<void, { id?: string }>(prefix('invoke:page-unmounted')),
  }
}

// Terminal-approval window events built from the generic factory.
export const terminalApprovalWindow = createRequestWindowEventa('terminal-approval')
const approvalSubmissionSchema = v.strictObject({ ...chatRequestSchema.entries, senderWebContentsId: v.number() })
const terminalCommandApprovalViewSchema = v.strictObject({
  kind: v.literal('terminal'),
  actionId: v.string(),
  expiresAt: v.number(),
  serverName: v.string(),
  submission: approvalSubmissionSchema,
  snapshot: terminalSnapshotSchema,
})
const confirmationApprovalViewSchema = v.strictObject({
  kind: v.literal('confirmation'),
  actionId: v.string(),
  expiresAt: v.number(),
  title: v.string(),
  detail: v.string(),
  cancelLabel: v.string(),
  allowLabel: v.string(),
  sessionId: v.string(),
  turnId: v.optional(v.string()),
  toolCallId: v.optional(v.string()),
  serverName: v.optional(v.string()),
  toolName: v.optional(v.string()),
})

export const terminalApprovalViewSchema = v.union([terminalCommandApprovalViewSchema, confirmationApprovalViewSchema])
export type TerminalApprovalView = v.InferOutput<typeof terminalApprovalViewSchema>
export type ApprovalPrompt = Omit<v.InferOutput<typeof confirmationApprovalViewSchema>, 'kind' | 'actionId' | 'expiresAt'>
