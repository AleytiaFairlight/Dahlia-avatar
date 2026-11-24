// App identity + error-reporting contracts (Electron `shared/eventa` app
// family). The Kirie host answers these from
// `dahlia-electron-app-info-compat.cs`; ids keep the Electron names so
// ported settings/about screens work unchanged.

import { defineInvokeEventa } from '@moeru/eventa'

/**
 * The version of the installed app, from `app.getVersion()` in the main process.
 *
 * Packaging can set a version that the renderer bundle does not know, for example
 * `electron-builder -c.extraMetadata.version`. Screens that show the app version use this value.
 */
export const electronAppGetVersion = defineInvokeEventa<string>('eventa:invoke:electron:app:get-version')
/** Whether the app runs on the Wayland Ozone backend, where Electron cannot read the cursor position reliably. */
export const electronAppIsWayland = defineInvokeEventa<boolean>('eventa:invoke:electron:app:is-wayland')
export const electronAppIconGet = defineInvokeEventa<boolean>('eventa:invoke:electron:app-icon:get')
export const electronAppIconSet = defineInvokeEventa<boolean, boolean>('eventa:invoke:electron:app-icon:set')
/**
 * The renderer sends the analytics switch to main. Main saves it and applies it to error reports from main, from the
 * renderers, and from native crashes, also on the next start before a renderer loads.
 */
export const electronErrorReportingSet = defineInvokeEventa<void, boolean>('eventa:invoke:electron:error-reporting:set')
