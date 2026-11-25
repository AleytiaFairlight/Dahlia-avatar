// Code-driven value formatting for the tray STATUS tab (`TrayStatusTab.vue`).
// Row labels come from i18n (`tamagotchi.electron.tray.status.*`, reported to
// the locale owners); values stay numeric or proper nouns so no per-locale
// value keys are needed.

import type { HostTrayPlatform } from '../../host-context/tray-status'

/** Formats a 0-100 share for a meter row, or null when the host has no reading. */
export function formatShare(value: unknown): string | null {
  if (typeof value !== 'number' || !Number.isFinite(value))
    return null
  return `${Math.round(value)}%`
}

/** Formats idle seconds as `45s`, `3m 12s`, or `2h 5m`. */
export function formatIdleDuration(totalSeconds: unknown): string | null {
  if (typeof totalSeconds !== 'number' || !Number.isFinite(totalSeconds) || totalSeconds < 0)
    return null
  const seconds = Math.floor(totalSeconds)
  if (seconds < 60)
    return `${seconds}s`
  const minutes = Math.floor(seconds / 60)
  if (minutes < 60)
    return `${minutes}m ${seconds % 60}s`
  return `${Math.floor(minutes / 60)}h ${minutes % 60}m`
}

/** Names the platform from the Kirie host flags; OS names are proper nouns. */
export function formatPlatformName(platform: HostTrayPlatform | null): string | null {
  if (!platform)
    return null
  let name: string | null = null
  if (platform.windows)
    name = 'Windows'
  else if (platform.macos)
    name = 'macOS'
  else if (platform.linux)
    name = 'Linux'
  if (!name)
    return null
  return platform.wayland ? `${name} (Wayland)` : name
}

/** Formats physical display pixels and scale, e.g. `2560x1440 @ 1.5x`. */
export function formatDisplaySize(width: unknown, height: unknown, scale: unknown): string | null {
  if (typeof width !== 'number' || typeof height !== 'number' || !Number.isFinite(width) || !Number.isFinite(height))
    return null
  const size = `${Math.round(width)}x${Math.round(height)}`
  if (typeof scale !== 'number' || !Number.isFinite(scale) || scale <= 0)
    return size
  return `${size} @ ${Math.round(scale * 100) / 100}x`
}
