// Window chrome bridge (Electron `window/close`, `window/minimize`,
// `window/toggle-maximize`, `window/get-controls-state`,
// `window/center-system-controls`, `window/controls-state-changed`).
// The Kirie host answers these per window from
// `dahlia-electron-window-chrome-compat.cs`. Follows the `chat.ts` owner
// module pattern: the Kirie host listens on the base channel id, so the
// `-send` suffix of the shared def is stripped for the invoke.

import type { ElectronWindowControlsState } from '../../shared/eventa'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import {
  electronGetWindowControlsState,
  electronWindowCenterSystemControls,
  electronWindowClose,
  electronWindowControlsStateChanged,
  electronWindowMinimize,
  electronWindowToggleMaximize,
} from '../../shared/eventa'
import { initializeHostContext, useHostEventaInvoke } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieWindowClose = kirieInvoke<EmptyPayload, EmptyPayload>(electronWindowClose.sendEvent.id)
const kirieWindowMinimize = kirieInvoke<EmptyPayload, EmptyPayload>(electronWindowMinimize.sendEvent.id)
const kirieWindowToggleMaximize = kirieInvoke<EmptyPayload, EmptyPayload>(electronWindowToggleMaximize.sendEvent.id)
const kirieGetWindowControlsState = kirieInvoke<ElectronWindowControlsState, EmptyPayload>(electronGetWindowControlsState.sendEvent.id)

export interface HostWindowChrome {
  close: () => Promise<void>
  minimize: () => Promise<void>
  toggleMaximize: () => Promise<void>
  getControlsState: () => Promise<ElectronWindowControlsState>
  centerSystemControls: (centerY?: number) => Promise<void>
  onControlsStateChanged: (listener: (state: ElectronWindowControlsState) => void) => () => void
}

/** Self-drawn title-bar actions for this window (`Window/TitleBar.vue`). */
export function useHostWindowChrome(): HostWindowChrome {
  const host = initializeHostContext()
  const close = defineInvoke(host.context, kirieWindowClose)
  const minimize = defineInvoke(host.context, kirieWindowMinimize)
  const toggleMaximize = defineInvoke(host.context, kirieWindowToggleMaximize)
  const getControlsState = defineInvoke(host.context, kirieGetWindowControlsState)
  const centerSystemControls = useHostEventaInvoke(electronWindowCenterSystemControls)

  return {
    close: async () => {
      await close({})
    },
    minimize: async () => {
      await minimize({})
    },
    toggleMaximize: async () => {
      await toggleMaximize({})
    },
    getControlsState: () => getControlsState({}),
    centerSystemControls: centerY => centerSystemControls(centerY == null ? {} : { centerY }),
    onControlsStateChanged: listener => host.context.on(electronWindowControlsStateChanged, ({ body }) => {
      if (body)
        listener(body)
    }),
  }
}
