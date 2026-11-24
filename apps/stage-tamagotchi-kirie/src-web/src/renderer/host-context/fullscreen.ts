// Fullscreen-mode + multi-window workspace bridge (Electron fullscreen
// family in `shared/eventa/fullscreen.ts`). The Kirie host answers these from
// `dahlia-electron-fullscreen-compat.cs`. Follows the `chat.ts` owner module
// pattern: invokes use the base channel id (the `-send` suffix stripped).

import type { Rectangle } from 'electron'

import type {
  FullscreenMode,
  FullscreenOpenRequest,
  FullscreenPack,
  FullscreenSurfaceId,
} from '../../shared/eventa/fullscreen'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import {
  electronFullscreenClose,
  electronFullscreenExit,
  electronFullscreenOpen,
  electronFullscreenPack,
  electronFullscreenRequestClose,
  electronFullscreenSetMode,
  electronFullscreenSurfaceChanged,
  electronMainWindowEnterFullscreen,
  electronMainWindowGetFullscreenState,
  electronMainWindowSetFullscreenBounds,
  electronWorkspaceWindowGetOpenRequest,
} from '../../shared/eventa/fullscreen'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieEnterFullscreen = kirieInvoke<{ bounds: Rectangle, workArea: Rectangle }, EmptyPayload>(electronMainWindowEnterFullscreen.sendEvent.id)
const kirieSetFullscreenBounds = kirieInvoke<EmptyPayload, { bounds: Rectangle, duration?: number, delay?: number, curve?: [number, number, number, number] }>(electronMainWindowSetFullscreenBounds.sendEvent.id)
const kirieSurfaceChanged = kirieInvoke<EmptyPayload, { surface?: FullscreenSurfaceId, mounted: FullscreenSurfaceId[] }>(electronFullscreenSurfaceChanged.sendEvent.id)
const kirieGetFullscreenState = kirieInvoke<{ home: Rectangle, workArea: Rectangle, surface?: FullscreenSurfaceId } | undefined, EmptyPayload>(electronMainWindowGetFullscreenState.sendEvent.id)
const kirieGetWorkspaceOpenRequest = kirieInvoke<FullscreenOpenRequest | undefined, EmptyPayload>(electronWorkspaceWindowGetOpenRequest.sendEvent.id)
const kirieFullscreenExit = kirieInvoke<EmptyPayload, { reason: string }>(electronFullscreenExit.sendEvent.id)
const kirieFullscreenSetMode = kirieInvoke<EmptyPayload, { mode: FullscreenMode }>(electronFullscreenSetMode.sendEvent.id)
const kirieFullscreenPack = kirieInvoke<FullscreenPack | undefined, EmptyPayload>(electronFullscreenPack.sendEvent.id)
const kirieFullscreenRequestClose = kirieInvoke<boolean, EmptyPayload>(electronFullscreenRequestClose.sendEvent.id)

export interface HostFullscreen {
  enter: () => Promise<{ bounds: Rectangle, workArea: Rectangle }>
  setBounds: (bounds: Rectangle, glide?: { duration?: number, delay?: number, curve?: [number, number, number, number] }) => Promise<void>
  reportSurface: (surface: FullscreenSurfaceId | undefined, mounted: FullscreenSurfaceId[]) => Promise<void>
  getState: () => Promise<{ home: Rectangle, workArea: Rectangle, surface?: FullscreenSurfaceId } | undefined>
  getWorkspaceOpenRequest: () => Promise<FullscreenOpenRequest | undefined>
  exit: (reason: string) => Promise<void>
  setMode: (mode: FullscreenMode) => Promise<void>
  pack: () => Promise<FullscreenPack | undefined>
  requestClose: () => Promise<boolean>
  onOpen: (listener: (request: FullscreenOpenRequest) => void) => () => void
  onClose: (listener: () => void) => () => void
}

/** Fullscreen islands (`single-window` main page, `multi-window` workspace page). */
export function useHostFullscreen(): HostFullscreen {
  const host = initializeHostContext()
  const enter = defineInvoke(host.context, kirieEnterFullscreen)
  const setBounds = defineInvoke(host.context, kirieSetFullscreenBounds)
  const reportSurface = defineInvoke(host.context, kirieSurfaceChanged)
  const getState = defineInvoke(host.context, kirieGetFullscreenState)
  const getWorkspaceOpenRequest = defineInvoke(host.context, kirieGetWorkspaceOpenRequest)
  const exit = defineInvoke(host.context, kirieFullscreenExit)
  const setMode = defineInvoke(host.context, kirieFullscreenSetMode)
  const pack = defineInvoke(host.context, kirieFullscreenPack)
  const requestClose = defineInvoke(host.context, kirieFullscreenRequestClose)

  return {
    enter: () => enter({}),
    setBounds: async (bounds, glide) => {
      await setBounds({ bounds, ...glide })
    },
    reportSurface: async (surface, mounted) => {
      await reportSurface({ surface, mounted })
    },
    getState: () => getState({}),
    getWorkspaceOpenRequest: () => getWorkspaceOpenRequest({}),
    exit: async (reason) => {
      await exit({ reason })
    },
    setMode: async (mode) => {
      await setMode({ mode })
    },
    pack: () => pack({}),
    requestClose: () => requestClose({}),
    onOpen: listener => host.context.on(electronFullscreenOpen, ({ body }) => {
      if (body)
        listener(body)
    }),
    onClose: listener => host.context.on(electronFullscreenClose, () => {
      listener()
    }),
  }
}
