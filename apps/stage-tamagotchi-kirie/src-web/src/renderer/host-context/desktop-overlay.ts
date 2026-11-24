// Desktop overlay readiness bridge (Electron `windows/desktop-overlay`
// `get-readiness`). The Kirie host answers it from its extra-window host
// (in-memory readiness; the overlay host is deferred). Follows the `chat.ts`
// owner module pattern: invokes use the base channel id (the `-send` suffix
// stripped).

import type { DesktopOverlayReadiness } from '../../shared/eventa'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { getDesktopOverlayReadinessContract } from '../../shared/eventa'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
const kirieGetReadiness = defineInvokeEventa<DesktopOverlayReadiness, EmptyPayload>(
  getDesktopOverlayReadinessContract.sendEvent.id.slice(0, -sendSuffix.length),
)

export function useHostDesktopOverlay(): () => Promise<DesktopOverlayReadiness> {
  const host = initializeHostContext()
  const getReadiness = defineInvoke(host.context, kirieGetReadiness)
  return async () => {
    return await getReadiness({})
  }
}
