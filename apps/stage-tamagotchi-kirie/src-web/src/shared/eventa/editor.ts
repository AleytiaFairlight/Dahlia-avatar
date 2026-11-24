// Editor + settings-devtools contracts (Electron `windows/editor` and
// `windows/settings` page invokes). The Kirie host answers these from
// `dahlia-electron-extra-windows-compat.cs` (editor) and the developer tools
// service (devtools open); ids keep the Electron names.

import { defineInvokeEventa } from '@moeru/eventa'

export const electronOpenEditor = defineInvokeEventa<void>('eventa:invoke:electron:windows:editor:open')
export const electronOpenSettingsDevtools = defineInvokeEventa('eventa:invoke:electron:windows:settings:devtools:open')
