// Controls-menu (app menu of the controls island) bridge (Electron
// `windows/controls-menu`). The Kirie host answers these from
// `dahlia-electron-controls-menu-compat.cs`. Follows the `chat.ts` owner
// module pattern: invokes use the base channel id.

import type { ControlsMenuAction, ControlsMenuRequest } from '../../shared/eventa/controls-menu'

import { defineInvoke, defineInvokeEventa, defineInvokeHandler } from '@moeru/eventa'

import {
  electronControlsMenuClosed,
  electronControlsMenuOpen,
  electronControlsMenuPageMounted,
  electronControlsMenuShow,
} from '../../shared/eventa/controls-menu'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieControlsMenuOpen = kirieInvoke<ControlsMenuAction | undefined, ControlsMenuRequest>(electronControlsMenuOpen.sendEvent.id)
const kirieControlsMenuPageMounted = kirieInvoke<EmptyPayload, EmptyPayload>(electronControlsMenuPageMounted.sendEvent.id)
// `closed` carries the action or nothing; `undefined` would drop the invoke
// on the Godot transport, so a dismissal without an action sends `{}`.
const kirieControlsMenuClosed = kirieInvoke<EmptyPayload, ControlsMenuAction | undefined | EmptyPayload>(electronControlsMenuClosed.sendEvent.id)

export interface HostControlsMenu {
  /** Opens the menu; resolves with the main-window action, or `undefined`. Rejects when the menu cannot show. */
  open: (request: ControlsMenuRequest) => Promise<ControlsMenuAction | undefined>
  /** Menu page: takes open requests from the host. */
  onShow: (listener: (request: ControlsMenuRequest) => void) => () => void
  /** Menu page: reports it can take requests. */
  pageMounted: () => Promise<void>
  /** Menu page: reports the menu closed with its exit animation. */
  closed: (action: ControlsMenuAction | undefined) => Promise<void>
}

export function useHostControlsMenu(): HostControlsMenu {
  const host = initializeHostContext()
  const open = defineInvoke(host.context, kirieControlsMenuOpen)
  const pageMounted = defineInvoke(host.context, kirieControlsMenuPageMounted)
  const closed = defineInvoke(host.context, kirieControlsMenuClosed)

  return {
    open: request => open(request),
    // Menu page: takes open requests from the host. The host shows the
    // window after the handler resolves, so the first frame holds the menu.
    onShow: listener => defineInvokeHandler(host.context, electronControlsMenuShow, async (request) => {
      listener(request)
    }),
    pageMounted: async () => {
      await pageMounted({})
    },
    closed: async (action) => {
      await closed(action === undefined ? {} : action)
    },
  }
}
