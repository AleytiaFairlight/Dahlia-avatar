// Dahlia: the tray companion popover beside the tray icon, after the tray
// companion popover of dasilva333/airi. This file ports only its main-process
// window shell from refs/dasilva/main: the Phase 1 shell (92294f419) with the
// transparency and prewarm fixes (c69b4ae01), the collapse resize (d1f711ee8),
// and the settings shortcut (d75ed1edf). The renderer page behind the `/tray`
// hash route, the BeamAvatar/Live2D work, and the analytics/sign-in pieces are
// ported separately. Branding here is Dahlia/Aleytia only.

import type { BrowserWindowConstructorOptions, Rectangle } from 'electron'

import type { I18n } from '../../libs/i18n'
import type { ServerChannel } from '../../services/airi/channel-server'
import type { SettingsWindowManager } from '../settings'

import { defineInvokeHandler } from '@moeru/eventa'
import { BrowserWindow, screen } from 'electron'
import { isMacOS } from 'std-env'

import icon from '../../../../resources/icon.png?asset'

import {
  electronOpenSettings,
  electronTrayPopoverClose,
  electronTrayPopoverGetPinState,
  electronTrayPopoverSetCollapsed,
  electronTrayPopoverTogglePin,
} from '../../../shared/eventa'
import { baseUrl, getPreloadPath, getRendererRoot, load, withHashRoute } from '../../libs/electron/location'
import { createWindowContext } from '../../libs/electron/window-context'
import { createReusableWindow } from '../../libs/electron/window-manager'
import { protectPrivilegedWindowNavigation, setWindowAlwaysOnTop, transparentWindowConfig } from '../shared'
import { showWindowOnAllWorkspaces } from '../shared/app-icon'
import { setupBaseWindowElectronInvokes } from '../shared/window'

export const TRAY_WINDOW_WIDTH = 420
export const TRAY_WINDOW_HEIGHT = 620
export const TRAY_WINDOW_HEIGHT_COLLAPSED = 525

export interface TrayWindowManager {
  getWindow: () => Promise<BrowserWindow>
  getOpenWindow: () => BrowserWindow | undefined
  isVisible: () => boolean
  toggle: (bounds?: Rectangle) => Promise<void>
  show: (bounds?: Rectangle) => Promise<void>
  hide: () => void
  isPinned: () => boolean
}

export function calculatePopoverPosition(
  trayBounds: Rectangle,
  windowSize: { width: number, height: number } = { width: TRAY_WINDOW_WIDTH, height: TRAY_WINDOW_HEIGHT },
): { x: number, y: number, notchOffset: number } {
  const display = screen.getDisplayNearestPoint({ x: trayBounds.x, y: trayBounds.y })
  const { workArea, bounds } = display

  const x = Math.round(trayBounds.x + trayBounds.width / 2 - windowSize.width / 2)
  let y = 0

  if (isMacOS) {
    y = Math.round(trayBounds.y + trayBounds.height + 4)
  }
  else {
    const isTaskbarBottom = workArea.y === 0 && workArea.height < bounds.height
    if (isTaskbarBottom) {
      y = Math.round(trayBounds.y - windowSize.height - 4)
    }
    else {
      y = Math.round(trayBounds.y + trayBounds.height + 4)
    }
  }

  const minX = workArea.x + 8
  const maxX = workArea.x + workArea.width - windowSize.width - 8
  const clampedX = Math.max(minX, Math.min(x, maxX))

  const iconCenter = trayBounds.x + trayBounds.width / 2
  const notchOffset = Math.round(iconCenter - clampedX)

  const minY = workArea.y + 4
  const maxY = Math.max(minY, workArea.y + workArea.height - windowSize.height - 4)
  const clampedY = Math.max(minY, Math.min(y, maxY))

  return { x: clampedX, y: clampedY, notchOffset }
}

function createTrayWindow(options?: BrowserWindowConstructorOptions): BrowserWindow {
  const window = new BrowserWindow({
    ...transparentWindowConfig(),
    title: 'Dahlia Pocket',
    width: TRAY_WINDOW_WIDTH,
    height: TRAY_WINDOW_HEIGHT,
    show: false,
    skipTaskbar: true,
    fullscreenable: false,
    icon,
    webPreferences: {
      preload: getPreloadPath(),
      sandbox: false,
    },
    // As the main window, a panel shows above the fullscreen Space of another app.
    type: isMacOS ? 'panel' : undefined,
    ...options,
  })

  setWindowAlwaysOnTop(window, true, 3)
  showWindowOnAllWorkspaces(window)
  if (isMacOS) {
    window.setWindowButtonVisibility(false)
  }

  protectPrivilegedWindowNavigation(window)

  return window
}

export function setupTrayWindowManager(params: {
  serverChannel: ServerChannel
  i18n: I18n
  settingsWindow?: SettingsWindowManager
}): TrayWindowManager {
  let isPinned = false
  let isCollapsed = false

  const reusable = createReusableWindow(async () => {
    const window = createTrayWindow()

    const { context } = createWindowContext(window)
    await setupBaseWindowElectronInvokes({
      context,
      window,
      serverChannel: params.serverChannel,
      i18n: params.i18n,
    })

    defineInvokeHandler(context, electronOpenSettings, async (payload) => {
      if (params.settingsWindow) {
        await params.settingsWindow.openWindow(payload?.route)
      }
    })

    defineInvokeHandler(context, electronTrayPopoverTogglePin, (pinned) => {
      isPinned = typeof pinned === 'boolean' ? pinned : !isPinned
      return isPinned
    })

    defineInvokeHandler(context, electronTrayPopoverGetPinState, () => isPinned)

    defineInvokeHandler(context, electronTrayPopoverSetCollapsed, (payload) => {
      isCollapsed = Boolean(payload?.collapsed)
      if (window && !window.isDestroyed()) {
        const bounds = window.getBounds()
        const targetHeight = isCollapsed ? TRAY_WINDOW_HEIGHT_COLLAPSED : TRAY_WINDOW_HEIGHT
        const display = screen.getDisplayNearestPoint({ x: bounds.x, y: bounds.y })
        const isTaskbarBottom = !isMacOS && display.workArea.y === 0 && display.workArea.height < display.bounds.height
        const deltaY = isTaskbarBottom ? bounds.height - targetHeight : 0
        window.setBounds({
          x: bounds.x,
          y: bounds.y + deltaY,
          width: bounds.width,
          height: targetHeight,
        }, false)
      }
    })

    defineInvokeHandler(context, electronTrayPopoverClose, () => {
      if (window && !window.isDestroyed()) {
        window.hide()
      }
    })

    window.on('blur', () => {
      if (!isPinned && window && !window.isDestroyed() && window.isVisible()) {
        window.hide()
      }
    })

    await load(window, withHashRoute(baseUrl(getRendererRoot()), '/tray'))

    return window
  })

  const show = async (bounds?: Rectangle) => {
    const window = await reusable.getWindow()
    const targetHeight = isCollapsed ? TRAY_WINDOW_HEIGHT_COLLAPSED : TRAY_WINDOW_HEIGHT
    if (bounds) {
      const pos = calculatePopoverPosition(bounds, { width: TRAY_WINDOW_WIDTH, height: targetHeight })
      window.setBounds({
        x: pos.x,
        y: pos.y,
        width: TRAY_WINDOW_WIDTH,
        height: targetHeight,
      }, false)
    }
    else {
      const currentBounds = window.getBounds()
      if (currentBounds.height !== targetHeight) {
        window.setBounds({
          ...currentBounds,
          height: targetHeight,
        }, false)
      }
    }
    window.show()
    window.focus()
  }

  const hide = () => {
    const window = reusable.getOpenWindow()
    if (window && !window.isDestroyed() && window.isVisible()) {
      window.hide()
    }
  }

  const toggle = async (bounds?: Rectangle) => {
    const existing = reusable.getOpenWindow()
    if (existing && !existing.isDestroyed() && existing.isVisible()) {
      existing.hide()
      return
    }
    await show(bounds)
  }

  // Pre-warm the window in the background shortly after startup so first click is instantaneous
  setTimeout(() => {
    void reusable.getWindow().catch((err) => {
      console.warn('[TrayWindow] Background pre-warm failed:', err)
    })
  }, 1500)

  return {
    getWindow: reusable.getWindow,
    getOpenWindow: reusable.getOpenWindow,
    isVisible: () => reusable.getOpenWindow()?.isVisible() ?? false,
    toggle,
    show,
    hide,
    isPinned: () => isPinned,
  }
}
