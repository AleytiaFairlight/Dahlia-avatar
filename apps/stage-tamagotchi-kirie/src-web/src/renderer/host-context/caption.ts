// Caption overlay follow-state bridge (Electron `windows/caption`). The
// Kirie host answers `caption-overlay:get-is-following-window` from its
// extra-window host (persisted follow switch) and emits
// `caption-overlay:is-following-window-changed` when it flips. Follows the
// `chat.ts` owner module pattern: invokes use the base channel id (the
// `-send` suffix stripped).

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { captionGetIsFollowingWindow, captionIsFollowingWindowChanged } from '../../shared/eventa'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
const kirieGetIsFollowingWindow = defineInvokeEventa<boolean, EmptyPayload>(
  captionGetIsFollowingWindow.sendEvent.id.slice(0, -sendSuffix.length),
)

export interface HostCaption {
  /** Caption page: reads whether the overlay follows the window. */
  getIsFollowingWindow: () => Promise<boolean>
  /** Caption page: follows follow-state changes the host owns. */
  onIsFollowingWindowChanged: (listener: (following: boolean) => void) => () => void
}

export function useHostCaption(): HostCaption {
  const host = initializeHostContext()
  const getFollowing = defineInvoke(host.context, kirieGetIsFollowingWindow)

  return {
    getIsFollowingWindow: () => getFollowing({}),
    onIsFollowingWindowChanged: listener => host.context.on(captionIsFollowingWindowChanged, ({ body }) => {
      if (body !== undefined)
        listener(body)
    }),
  }
}
