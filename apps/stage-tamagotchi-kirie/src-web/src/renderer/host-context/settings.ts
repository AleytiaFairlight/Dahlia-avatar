// Settings window bridge (Electron `windows/settings` page invokes). The
// Kirie host answers `settings:open` from `SettingsWindowManager` and emits
// `settings:navigate` for in-window route changes. Follows the `chat.ts`
// owner module pattern: invokes use the base channel id (the `-send` suffix
// stripped).

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import { electronOpenSettings, electronSettingsNavigate } from '../../shared/eventa'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieOpenSettings = kirieInvoke<EmptyPayload, { route?: string }>(electronOpenSettings.sendEvent.id)

export interface HostSettings {
  /** Opens the settings window, optionally at a route. */
  open: (route?: string) => Promise<void>
  /** Settings page: follows route changes the host asks for. */
  onNavigate: (listener: (route: string) => void) => () => void
}

export function useHostSettings(): HostSettings {
  const host = initializeHostContext()
  const openSettings = defineInvoke(host.context, kirieOpenSettings)

  return {
    open: async (route) => {
      await openSettings(route === undefined ? {} : { route })
    },
    onNavigate: listener => host.context.on(electronSettingsNavigate, ({ body }) => {
      if (body?.route)
        listener(body.route)
    }),
  }
}
