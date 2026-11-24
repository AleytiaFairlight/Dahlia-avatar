import type { DevicePermission, DevicePermissionStatus } from '@proj-airi/stage-ui/stores/device-permissions'

import type { AiriMicrophonePermissionState } from '../../shared/eventa'

import { useHostMicrophonePermission } from '@proj-airi/stage-host-context'
import { formatAccelerator } from '@proj-airi/stage-shared/global-shortcut'

import { useHostGlobalShortcuts } from '../host-context/global-shortcuts'
import { PUSH_TO_TALK_TRY_SHORTCUT_ID, usePushToTalkShortcutSettings, usePushToTalkTry } from './use-push-to-talk-shortcut'

// NOTE: `useHostGlobalShortcuts` is not re-exported from
// `@proj-airi/stage-host-context` (the host-context `index.ts`, owned by
// another crew) yet, so this imports it by relative path. Prefer the package
// import once the re-export lands.

/** Maps the host microphone permission. The Kirie host owns it, so there is no `restricted` policy state. */
function toPermissionStatus(status: AiriMicrophonePermissionState): DevicePermissionStatus {
  if (status === 'granted')
    return 'granted'
  if (status === 'denied')
    return 'denied'
  return 'not-determined'
}

/**
 * Returns the operating system permissions of this desktop.
 *
 * - Microphone: the host owns the permission on every platform. The prompt UI
 *   is host-driven (the host asks, the renderer shows `microphone-permission-prompt`
 *   and resolves the prompt), so `request` re-reads the state instead of prompting.
 * - Accessibility for the Push to Talk shortcut (macOS only). Unlike Electron,
 *   the host has no silent trust query (`isTrustedAccessibilityClient`), so
 *   `check` probes with a try registration and removes it again. The probe can
 *   surface the macOS prompt on its first run. (Host gap: a `global-shortcuts`
 *   trust query would let `check` answer without registering.)
 * - No Screen Recording entry: the host reports screen capture as unsupported
 *   (`useHostScreenCapture().isSupported === false`), so there is nothing to
 *   capture or consent to.
 *
 * Registration must finish before the startup check, so the platform comes from the user agent,
 * which is available at once.
 */
export function useDevicePermissions(): DevicePermission[] {
  const microphone = useHostMicrophonePermission()
  const { register, unregister } = useHostGlobalShortcuts()
  const { accelerator } = usePushToTalkShortcutSettings()
  const tryShortcut = usePushToTalkTry(async () => await probeAccessibility() === 'granted')

  /** Registers the try binding and removes it again. Success means the host hook observes keys. */
  async function probeAccessibility(): Promise<DevicePermissionStatus> {
    const binding = { modifiers: [...accelerator.value.modifiers], key: accelerator.value.key }
    try {
      const result = await register({ id: PUSH_TO_TALK_TRY_SHORTCUT_ID, accelerator: binding, scope: 'global', receiveKeyUps: true, description: 'Push to Talk permission probe' })
      return result.ok ? 'granted' : 'not-determined'
    }
    catch {
      return 'not-determined'
    }
    finally {
      await unregister(PUSH_TO_TALK_TRY_SHORTCUT_ID).catch(() => {})
    }
  }

  const isMacOS = /Macintosh|Mac OS X/.test(navigator.userAgent)

  const microphonePermission: DevicePermission = {
    id: 'microphone',
    kind: 'microphone',
    titleKey: 'settings.dialogs.onboarding.permissions.microphoneTitle',
    descriptionKey: 'settings.dialogs.onboarding.permissions.microphoneDescription',
    check: async () => toPermissionStatus(await microphone.refresh()),
    request: async () => {
      await microphone.refresh()
    },
  }

  if (!isMacOS)
    return [microphonePermission]

  return [
    microphonePermission,
    {
      id: 'accessibility',
      kind: 'accessibility',
      titleKey: 'settings.dialogs.onboarding.permissions.accessibilityTitle',
      descriptionKey: 'settings.dialogs.onboarding.permissions.accessibilityDescription',
      settingsLocationKey: 'settings.dialogs.onboarding.permissions.flow.accessibility.location',
      // Accessibility lets the Push to Talk shortcut work in other apps, so the step shows that shortcut.
      shortcutKeys: () => formatAccelerator(accelerator.value).replaceAll('Key', '').replaceAll('Digit', '').split('+'),
      tryShortcut,
      check: () => probeAccessibility(),
      request: () => probeAccessibility().then(() => undefined),
    },
  ]
}
