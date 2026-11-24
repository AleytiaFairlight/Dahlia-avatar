// App identity + error-reporting bridge (Electron `app:*` family). The
// Kirie host answers `app:get-version` and `app:is-wayland` from its app
// service; `app-icon:get/set` and `error-reporting:set` from its
// extra-window host. Follows the `chat.ts` owner module pattern: invokes use
// the base channel id (the `-send` suffix stripped).

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import {
  electronAppGetVersion,
  electronAppIconGet,
  electronAppIconSet,
  electronAppIsWayland,
  electronErrorReportingSet,
} from '../../shared/eventa/app-info'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieAppGetVersion = kirieInvoke<string, EmptyPayload>(electronAppGetVersion.sendEvent.id)
const kirieAppIsWayland = kirieInvoke<boolean, EmptyPayload>(electronAppIsWayland.sendEvent.id)
const kirieAppIconGet = kirieInvoke<boolean, EmptyPayload>(electronAppIconGet.sendEvent.id)
const kirieAppIconSet = kirieInvoke<boolean, boolean>(electronAppIconSet.sendEvent.id)
const kirieErrorReportingSet = kirieInvoke<EmptyPayload, boolean>(electronErrorReportingSet.sendEvent.id)

export interface HostAppInfo {
  /** Installed app version (`package.json` here, like `app.getVersion()` there). */
  getVersion: () => Promise<string>
  /** Whether the app runs on the Wayland Ozone backend. */
  isWayland: () => Promise<boolean>
  /** Whether the app icon is set (window icon state the host owns). */
  appIconGet: () => Promise<boolean>
  /** Sets the app icon state the host owns. */
  appIconSet: (enabled: boolean) => Promise<boolean>
  /** Sends the analytics switch to the host; it applies to host error reports too. */
  errorReportingSet: (enabled: boolean) => Promise<void>
}

export function useHostAppInfo(): HostAppInfo {
  const host = initializeHostContext()
  const getVersion = defineInvoke(host.context, kirieAppGetVersion)
  const isWayland = defineInvoke(host.context, kirieAppIsWayland)
  const appIconGet = defineInvoke(host.context, kirieAppIconGet)
  const appIconSet = defineInvoke(host.context, kirieAppIconSet)
  const errorReportingSet = defineInvoke(host.context, kirieErrorReportingSet)

  return {
    getVersion: () => getVersion({}),
    isWayland: () => isWayland({}),
    appIconGet: () => appIconGet({}),
    appIconSet: enabled => appIconSet(enabled),
    errorReportingSet: async (enabled) => {
      await errorReportingSet(enabled)
    },
  }
}
