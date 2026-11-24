// Inlay (voice overlay) contracts (Electron `windows/inlay`). The Kirie host
// answers these from `dahlia-electron-extra-windows-compat.cs`; ids keep the
// Electron names so the ported `/inlay` page works unchanged.

import { defineInvokeEventa } from '@moeru/eventa'

/** Shows the inlay without focus. The tray menu opens it with focus. */
export const electronOpenInlay = defineInvokeEventa<void>('eventa:invoke:electron:windows:inlay:open')
/** Moves a dragged inlay back to the bottom center of the primary display. The inlay calls it when it has been idle. */
export const electronInlayReturnHome = defineInvokeEventa<void>('eventa:invoke:electron:windows:inlay:return-home')
