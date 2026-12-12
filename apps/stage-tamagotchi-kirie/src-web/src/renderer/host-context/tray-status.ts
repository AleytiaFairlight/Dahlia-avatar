// Tray STATUS tab sources (Godot host, avatar/apps/stage-tamagotchi-kirie/src-godot/scripts):
// - dahlia-pc-state-service.cs (`eventa:invoke:dahlia:pc-state:get`): CPU and
//   memory shares, GPU share, idle seconds, and the foreground app/title.
// - dahlia-device-service.cs (`eventa:invoke:dahlia:host-name:get`): host name.
// - kirie-app-service.cs (`eventa:invoke:electron:app:get-version` and the
//   `...:is-windows` / `...:is-macos` / `...:is-linux` / `...:is-wayland`
//   flags): app version and platform.
// - current-display-snapshot-service.cs
//   (`eventa:invoke:airi:desktop:current-display:get`): primary display bounds
//   and scale (kept raw here; `useHostDisplays` converts to CSS pixels and
//   drops the scale the hardware section needs).
//
// This module is the tray status tab's only host-context addition. Tray tab
// components import it by relative path; the tray owner re-exports it from
// `./index` when it wires the tabs up. Do NOT edit other agents' files.

import type { AiriDesktopDisplaySnapshot } from '../../shared/eventa'
import type { DahliaPcState } from '../../shared/eventa/dahlia'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'
import { errorMessageFrom } from '@moeru/std'
import { shallowRef } from 'vue'

import { airiGetCurrentDisplaySnapshot } from '../../shared/eventa'
import { dahliaHostInvoke } from '../dahlia-host'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const kirieAppGetVersion = defineInvokeEventa<string, EmptyPayload>('eventa:invoke:electron:app:get-version')
const kirieAppIsWindows = defineInvokeEventa<boolean, EmptyPayload>('eventa:invoke:electron:app:is-windows')
const kirieAppIsMacOS = defineInvokeEventa<boolean, EmptyPayload>('eventa:invoke:electron:app:is-macos')
const kirieAppIsLinux = defineInvokeEventa<boolean, EmptyPayload>('eventa:invoke:electron:app:is-linux')
const kirieAppIsWayland = defineInvokeEventa<boolean, EmptyPayload>('eventa:invoke:electron:app:is-wayland')

/** How often the tab re-reads the PC state (matches `useHostDisplays`). */
const trayStatusPollIntervalMs = 5000

export interface HostTrayPlatform {
  windows: boolean
  macos: boolean
  linux: boolean
  wayland: boolean
}

const pcState = shallowRef<DahliaPcState | null>(null)
const hostName = shallowRef<string | null>(null)
const appVersion = shallowRef<string | null>(null)
const platform = shallowRef<HostTrayPlatform | null>(null)
const display = shallowRef<AiriDesktopDisplaySnapshot | null>(null)
const updatedAt = shallowRef<number | null>(null)
const lastError = shallowRef<string | null>(null)
const isLoading = shallowRef(true)

let staticLoaded = false
let refreshStarted = false
let refreshStopped = false
let refreshTimer: ReturnType<typeof setTimeout> | undefined
let reportedRefreshError = false

function noteRefreshError(error: unknown) {
  const message = errorMessageFrom(error) ?? 'Unknown error'
  lastError.value = message
  if (!reportedRefreshError) {
    console.error('[host-context] Failed to refresh tray status.', error)
    reportedRefreshError = true
  }
}

/** Reads the live PC state; keeps the previous sample when the host fails. */
async function fetchPcState() {
  try {
    // The host measures the CPU share between two answers, so `cpu` reads
    // null until this poll's second sample.
    pcState.value = await dahliaHostInvoke<DahliaPcState>('dahlia:pc-state')
    updatedAt.value = Date.now()
  }
  catch (error) {
    noteRefreshError(error)
  }
}

/** Reads the facts that never change while the app runs; kept after one load. */
async function fetchStaticFacts() {
  if (staticLoaded)
    return

  const host = initializeHostContext()
  try {
    const [name, version, windows, macos, linux, wayland] = await Promise.all([
      dahliaHostInvoke<string>('dahlia:host-name'),
      defineInvoke(host.context, kirieAppGetVersion)({}),
      defineInvoke(host.context, kirieAppIsWindows)({}),
      defineInvoke(host.context, kirieAppIsMacOS)({}),
      defineInvoke(host.context, kirieAppIsLinux)({}),
      defineInvoke(host.context, kirieAppIsWayland)({}),
    ])
    hostName.value = name
    appVersion.value = version
    platform.value = { windows, macos, linux, wayland }
    staticLoaded = true
  }
  catch (error) {
    noteRefreshError(error)
  }
}

/** Reads the primary display snapshot; keeps the previous one on failure. */
async function fetchDisplay() {
  const host = initializeHostContext()
  try {
    display.value = await defineInvoke(host.context, airiGetCurrentDisplaySnapshot)({})
  }
  catch (error) {
    noteRefreshError(error)
  }
}

/** Re-reads every tray status source once. Never rejects; failures land on `lastError`. */
export async function refreshTrayStatus() {
  lastError.value = null
  await fetchPcState()
  await fetchStaticFacts()
  await fetchDisplay()
  isLoading.value = false
  if (!lastError.value)
    reportedRefreshError = false
}

async function tickTrayStatus() {
  if (refreshStopped)
    return

  await refreshTrayStatus()
  if (!refreshStopped)
    refreshTimer = setTimeout(tickTrayStatus, trayStatusPollIntervalMs)
}

function startTrayStatusRefresh() {
  if (refreshStarted)
    return

  refreshStarted = true
  refreshStopped = false
  tickTrayStatus()
    .catch(error => console.error('[host-context] Tray status refresh stopped.', error))
}

function stopTrayStatusRefresh() {
  refreshStopped = true
  if (refreshTimer)
    clearTimeout(refreshTimer)
  refreshTimer = undefined
}

if (import.meta.hot)
  import.meta.hot.dispose(stopTrayStatusRefresh)

export interface HostTrayStatus {
  pcState: typeof pcState
  hostName: typeof hostName
  appVersion: typeof appVersion
  platform: typeof platform
  display: typeof display
  updatedAt: typeof updatedAt
  lastError: typeof lastError
  isLoading: typeof isLoading
  /** Re-reads every source now (the tab's refresh button); never rejects. */
  refresh: () => Promise<void>
}

/** Live runtime metrics and hardware stats for the tray STATUS tab. Starts polling on first use. */
export function useHostTrayStatus(): HostTrayStatus {
  startTrayStatusRefresh()
  return {
    pcState,
    hostName,
    appVersion,
    platform,
    display,
    updatedAt,
    lastError,
    isLoading,
    refresh: refreshTrayStatus,
  }
}
