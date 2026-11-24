// Inlay (voice overlay) bridge (Electron `windows/inlay`). The Kirie host
// answers these from `dahlia-electron-extra-windows-compat.cs`. Follows the
// `chat.ts` owner module pattern: invokes use the base channel id.

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { electronInlayReturnHome, electronOpenInlay } from '../../shared/eventa/inlay'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
const kirieOpenInlay = defineInvokeEventa<EmptyPayload, EmptyPayload>(
  electronOpenInlay.sendEvent.id.slice(0, -sendSuffix.length),
)
const kirieInlayReturnHome = defineInvokeEventa<EmptyPayload, EmptyPayload>(
  electronInlayReturnHome.sendEvent.id.slice(0, -sendSuffix.length),
)

export interface HostInlay {
  /** Shows the inlay; speech shows it without focus. */
  open: () => Promise<void>
  /** Inlay page: moves the window back to the bottom center of the primary display. */
  returnHome: () => Promise<void>
}

export function useHostInlay(): HostInlay {
  const host = initializeHostContext()
  const open = defineInvoke(host.context, kirieOpenInlay)
  const returnHome = defineInvoke(host.context, kirieInlayReturnHome)

  return {
    open: async () => {
      await open({})
    },
    returnHome: async () => {
      await returnHome({})
    },
  }
}
