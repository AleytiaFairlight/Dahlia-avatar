// Editor window bridge (Electron `windows/editor`). The Kirie host answers
// this from `dahlia-electron-extra-windows-compat.cs`. Follows the `chat.ts`
// owner module pattern: invokes use the base channel id.

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { electronOpenEditor } from '../../shared/eventa/editor'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
const kirieOpenEditor = defineInvokeEventa<EmptyPayload, EmptyPayload>(
  electronOpenEditor.sendEvent.id.slice(0, -sendSuffix.length),
)

export function useHostEditor(): () => Promise<void> {
  const host = initializeHostContext()
  const open = defineInvoke(host.context, kirieOpenEditor)
  return async () => {
    await open({})
  }
}
