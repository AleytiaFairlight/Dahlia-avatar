// Tray CONTROLS tab bridge (the tray popover `Controls` tab in
// `../components/tray/TrayControlsTab.vue`). The tab only reads and drives
// controls the Kirie host answers today; the controls-menu page (another
// agent) owns the full customizer, so the tab links to its route instead of
// opening another window.
//
// Host contracts used here (all answered by the Godot host):
// - `electronOpenChat` / `electronGetChatButtonState` /
//   `electronChatButtonStateChanged` (chat window manager)
// - `electronOpenSettings` (SettingsWindowManager, with an optional route)
// - `electronAppQuit` (Main)
// - platform `hostWindow.setAlwaysOnTop` / `centerOnCurrentDisplay`
//   (kirie-shell-window.cs)
// Follows the `chat.ts` owner module pattern: invokes use the base channel
// id (the `-send` suffix stripped).

import type { ChatButtonState } from '../../shared/eventa'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { electronChatButtonStateChanged, electronGetChatButtonState } from '../../shared/eventa'
import { useHostAppQuit } from './app'
import { useHostChat } from './chat'
import { initializeHostContext } from './owner'
import { useHostSettings } from './settings'
import { useHostAlwaysOnTop, useHostWindowCenter } from './window-actions'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieGetChatButtonState = kirieInvoke<ChatButtonState, EmptyPayload>(electronGetChatButtonState.sendEvent.id)

export interface HostTrayControls {
  /** Opens the chat window. */
  openChat: () => Promise<void>
  /** Reads which chat window the island button reflects (for the chat tile state). */
  getChatButtonState: () => Promise<ChatButtonState>
  /** Follows chat button-state changes the host owns. */
  onChatButtonStateChanged: (listener: (state: ChatButtonState) => void) => () => void
  /** Opens the settings window, optionally at a route (for example Hearing). */
  openSettings: (route?: string) => Promise<void>
  /** Quits the app. */
  quitApp: () => Promise<void>
  /** Pins or unpins the main window above other windows. */
  setAlwaysOnTop: (on: boolean) => Promise<void>
  /** Moves the main window back to the center of its display. */
  centerMainWindow: () => Promise<void>
}

/** Host actions behind the tray CONTROLS tab. */
export function useHostTrayControls(): HostTrayControls {
  const host = initializeHostContext()
  const getChatButtonState = defineInvoke(host.context, kirieGetChatButtonState)
  const openChat = useHostChat()
  const { open: openSettings } = useHostSettings()
  const quitApp = useHostAppQuit()
  const setAlwaysOnTop = useHostAlwaysOnTop()
  const centerMainWindow = useHostWindowCenter()

  return {
    openChat,
    getChatButtonState: () => getChatButtonState({}),
    onChatButtonStateChanged: listener => host.context.on(electronChatButtonStateChanged, ({ body }) => {
      if (body)
        listener(body)
    }),
    openSettings,
    quitApp,
    setAlwaysOnTop,
    centerMainWindow,
  }
}
