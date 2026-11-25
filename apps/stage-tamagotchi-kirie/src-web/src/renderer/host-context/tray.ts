import type { WatchSource } from 'vue'

import type { AiriTrayLabels } from '../../shared/eventa'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'
import { watch } from 'vue'

import { airiTraySetLabels } from '../../shared/eventa'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

type Translate = (key: string) => string

const labelKeyPrefix = 'tamagotchi.electron.tray.menu.labels.label'

/** Translates the tray labels with the Electron tray keys. */
function createHostTrayLabels(t: Translate): AiriTrayLabels {
  const label = (key: string) => t(`${labelKeyPrefix}.${key}`)

  return {
    show: label('show'),
    adjustSizes: label('adjust_sizes'),
    recommendedSize: label('recommended_size'),
    fullHeight: label('full_height'),
    halfHeight: label('half_height'),
    fullScreen: label('full_screen'),
    alignTo: label('align_to'),
    center: label('center'),
    topLeft: label('top_left'),
    topRight: label('top_right'),
    bottomLeft: label('bottom_left'),
    bottomRight: label('bottom_right'),
    settings: label('settings'),
    about: label('about'),
    openInlay: label('open_inlay'),
    openWidgets: label('open_widgets'),
    openCaption: label('open_caption'),
    captionOverlay: label('caption_overlay'),
    followWindow: label('follow_window'),
    resetPosition: label('reset_position'),
    devtools: label('devtools'),
    troubleshootBeatSync: label('troubleshoot_beatsync'),
    quit: label('quit'),
  }
}

interface HostTrayLabelsOptions {
  locale: WatchSource<string>
  t: Translate
}

/** Sends translated tray labels to Godot at start and after each locale change. Call it only from the main renderer. */
export function startHostTrayLabels(options: HostTrayLabelsOptions): () => void {
  const host = initializeHostContext()
  const setLabels = defineInvoke(host.context, airiTraySetLabels)

  return watch(options.locale, () => {
    setLabels(createHostTrayLabels(options.t)).catch((error) => {
      console.warn('[host-context] Failed to update the tray labels:', error)
    })
  }, { immediate: true })
}

// Tray companion shell (popover) contracts. The Kirie host answers these from
// `dahlia-tray-companions.cs` (`TrayCompanionShellEvents`); ids keep the
// sibling Electron port's names (`electronTrayPopover*` in
// `apps/stage-tamagotchi/src/shared/eventa`). The C# and TypeScript tests
// assert the tags stay in sync: invokes travel on tag + '-send'.
const kirieTrayPopoverClose = defineInvokeEventa<void, EmptyPayload>('eventa:invoke:electron:windows:tray:close')
const kirieTrayPopoverGetPinState = defineInvokeEventa<boolean, EmptyPayload>('eventa:invoke:electron:windows:tray:get-pin-state')
const kirieTrayPopoverTogglePin = defineInvokeEventa<boolean, boolean>('eventa:invoke:electron:windows:tray:toggle-pin')
const kirieTrayPopoverSetCollapsed = defineInvokeEventa<void, TrayPopoverCollapsedPayload>('eventa:invoke:electron:windows:tray:set-collapsed')

export interface TrayPopoverCollapsedPayload {
  collapsed: boolean
}

export interface HostTrayPopover {
  /** Hides the shell window. The manager answers, like Electron's close handler. */
  close: () => Promise<void>
  /** Whether the shell stays when another window takes the focus. */
  getPinState: () => Promise<boolean>
  /**
   * Flips the blur-hide pin. Resolves with the pin the host kept.
   * Unlike Electron (which flips when called without an argument), Kirie
   * always sends the pin: the Godot transport drops content-less invokes.
   */
  togglePin: (pinned: boolean) => Promise<boolean>
  /** Collapses the shell header to its compact bar, or expands it. */
  setCollapsed: (collapsed: boolean) => Promise<void>
}

/** Drives the tray companion shell from its page. The host owns the window. */
export function useHostTrayPopover(): HostTrayPopover {
  const host = initializeHostContext()
  const close = defineInvoke(host.context, kirieTrayPopoverClose)
  const getPinState = defineInvoke(host.context, kirieTrayPopoverGetPinState)
  const togglePin = defineInvoke(host.context, kirieTrayPopoverTogglePin)
  const setCollapsed = defineInvoke(host.context, kirieTrayPopoverSetCollapsed)

  return {
    close: () => close({}),
    getPinState: () => getPinState({}),
    togglePin: pinned => togglePin(pinned),
    setCollapsed: async (collapsed) => {
      await setCollapsed({ collapsed })
    },
  }
}
