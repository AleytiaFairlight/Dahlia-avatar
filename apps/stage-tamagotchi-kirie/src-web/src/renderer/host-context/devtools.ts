// Developer tools bridge (Electron `windows/devtools` + the settings
// devtools entry). The Kirie host answers `main:devtools:open` and
// `devtools:open` from the developer tools service and `settings:devtools:open`
// from its extra-window host. Follows the `chat.ts` owner module pattern:
// invokes use the base channel id (the `-send` suffix stripped).

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { electronOpenDevtoolsWindow, electronOpenMainDevtools } from '../../shared/eventa'
import { electronOpenSettingsDevtools } from '../../shared/eventa/editor'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieOpenMainDevtools = kirieInvoke<EmptyPayload, EmptyPayload>(electronOpenMainDevtools.sendEvent.id)
const kirieOpenDevtoolsWindow = kirieInvoke<EmptyPayload, { key: string, route?: string, width?: number, height?: number, x?: number, y?: number }>(electronOpenDevtoolsWindow.sendEvent.id)
const kirieOpenSettingsDevtools = kirieInvoke<EmptyPayload, EmptyPayload>(electronOpenSettingsDevtools.sendEvent.id)

export interface OpenDevtoolsWindowRequest {
  key: string
  route?: string
  width?: number
  height?: number
  x?: number
  y?: number
}

export interface HostDevtools {
  /** Opens the main window's developer tools. */
  openMainDevtools: () => Promise<void>
  /** Opens a keyed developer tools window (the io-tracer workbench). */
  openDevtoolsWindow: (request: OpenDevtoolsWindowRequest) => Promise<void>
  /** Opens the settings window's developer tools. */
  openSettingsDevtools: () => Promise<void>
}

export function useHostDevtools(): HostDevtools {
  const host = initializeHostContext()
  const openMain = defineInvoke(host.context, kirieOpenMainDevtools)
  const openWindow = defineInvoke(host.context, kirieOpenDevtoolsWindow)
  const openSettings = defineInvoke(host.context, kirieOpenSettingsDevtools)

  return {
    openMainDevtools: async () => {
      await openMain({})
    },
    openDevtoolsWindow: async (request) => {
      await openWindow(request)
    },
    openSettingsDevtools: async () => {
      await openSettings({})
    },
  }
}
