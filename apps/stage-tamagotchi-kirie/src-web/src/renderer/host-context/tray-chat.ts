// Tray chat tab bridges (Kirie Godot host). The tray popover's chat tab
// (components/tray/tray-chat-tab.vue) reaches the host only through here, so
// the tab stays free of transport details.
//
// Served today:
// - Opening the full chat window (`useHostChat`, answered by the Godot
//   `OpenChat` contract in src-godot/scripts/AiriDesktopContracts.cs).
// - The microphone permission state (`useHostMicrophonePermission`).
//
// Stubbed (reported, never crashing):
// - The `dahlia:quick-chat` window ops (pin/hide). `dahliaHostInvoke`
//   rejects them because the Godot host serves no such capability yet, so the
//   stubs warn and resolve `undefined`, like an unanswered host op, until the
//   host grows the capability.
// - Whisper transcription needs no host bridge. Dictation runs in the
//   renderer through the hearing store (`VoiceInputButton` inside the Dahlia
//   chat), gated by the microphone permission bridge above. Voice mute needs
//   none either: it travels on the speech bus between renderers.

import type { HostMicrophonePermission } from './microphone-permission'

import { useHostChat } from './chat'
import { useHostMicrophonePermission } from './microphone-permission'

export interface HostTrayChat {
  /** Opens the full chat window through the Godot host. */
  openFullChat: () => Promise<void>
}

/** Opens the full chat window from the tray chat tab. */
export function useHostTrayChat(): HostTrayChat {
  const openChat = useHostChat()

  return {
    openFullChat: () => openChat(),
  }
}

export interface HostTrayQuickChat {
  /**
   * `false` until the Godot host serves `dahlia:quick-chat`. The ops below
   * warn and resolve `undefined` meanwhile, mirroring an unanswered host op.
   */
  readonly supported: false
  /** Pins the quick chat window once the host serves the op. Stubbed. */
  pin: () => Promise<undefined>
  /** Hides the quick chat window once the host serves the op. Stubbed. */
  hide: () => Promise<undefined>
}

function stubQuickChatOp(op: 'pin' | 'hide'): () => Promise<undefined> {
  return async () => {
    console.warn(`[host-context] The host can't do that yet (dahlia:quick-chat/${op} isn't a Kirie capability).`)
    return undefined
  }
}

/** Quick-chat window ops for the tray chat tab. Stubbed until the host serves them. */
export function useHostTrayQuickChat(): HostTrayQuickChat {
  return {
    supported: false,
    pin: stubQuickChatOp('pin'),
    hide: stubQuickChatOp('hide'),
  }
}

/** Microphone permission for the tray chat tab's voice input. Served by the host. */
export function useHostTrayChatVoice(): HostMicrophonePermission {
  return useHostMicrophonePermission()
}
