// IO-trace recording + hub bridge (Electron `io-trace-recording:*` and
// `io-trace-hub:*` families). The Kirie host answers these from its in-host
// trace hub (`kirie-io-trace.cs`); ids keep the Electron names. Follows the
// `chat.ts` owner module pattern: invokes use the base channel id (the
// `-send` suffix stripped), and the hub feed types stay the local mirrors
// from `shared/eventa/io-trace.ts` until the typed tracer feed lands.

import type {
  ElectronIOTraceHubState,
  ElectronIOTraceRecordingState,
  ElectronTraceFeedMessage,
} from '../../shared/eventa/io-trace'

import { defineInvoke, defineInvokeEventa } from '@moeru/eventa'

import {
  ioTraceHubEmit,
  ioTraceHubFeed,
  ioTraceHubGet,
  ioTraceHubPing,
  ioTraceHubResync,
  ioTraceHubSetCollecting,
  ioTraceHubSetTracks,
  ioTraceHubSubscribe,
  ioTraceHubUnsubscribe,
  ioTraceHubWanted,
  ioTraceRecordingChanged,
  ioTraceRecordingGet,
  ioTraceRecordingSetEnabled,
} from '../../shared/eventa/io-trace'
import { initializeHostContext } from './owner'

type EmptyPayload = Record<string, never>

const sendSuffix = '-send'
function kirieInvoke<Res, Req>(id: string) {
  return defineInvokeEventa<Res, Req>(id.slice(0, -sendSuffix.length))
}

const kirieRecordingGet = kirieInvoke<ElectronIOTraceRecordingState, EmptyPayload>(ioTraceRecordingGet.sendEvent.id)
const kirieRecordingSetEnabled = kirieInvoke<ElectronIOTraceRecordingState, { enabled: boolean }>(ioTraceRecordingSetEnabled.sendEvent.id)
const kirieHubEmit = kirieInvoke<EmptyPayload, { records: unknown[] }>(ioTraceHubEmit.sendEvent.id)
const kirieHubPing = kirieInvoke<number, EmptyPayload>(ioTraceHubPing.sendEvent.id)
const kirieHubGet = kirieInvoke<ElectronIOTraceHubState, EmptyPayload>(ioTraceHubGet.sendEvent.id)
const kirieHubSetCollecting = kirieInvoke<ElectronIOTraceHubState, { collecting: boolean }>(ioTraceHubSetCollecting.sendEvent.id)
const kirieHubSubscribe = kirieInvoke<{ messages: ElectronTraceFeedMessage[], traceClock: string }, { tracks: string[] | '*' }>(ioTraceHubSubscribe.sendEvent.id)
const kirieHubSetTracks = kirieInvoke<EmptyPayload, { tracks: string[] | '*' }>(ioTraceHubSetTracks.sendEvent.id)
const kirieHubUnsubscribe = kirieInvoke<EmptyPayload, EmptyPayload>(ioTraceHubUnsubscribe.sendEvent.id)

export type IoTraceTrackSelection = string[] | '*'

export interface HostIoTraceRecording {
  get: () => Promise<ElectronIOTraceRecordingState>
  setEnabled: (enabled: boolean) => Promise<ElectronIOTraceRecordingState>
  onChanged: (listener: (state: ElectronIOTraceRecordingState) => void) => () => void
}

export interface HostIoTraceHub {
  emit: (records: unknown[]) => Promise<void>
  ping: () => Promise<number>
  get: () => Promise<ElectronIOTraceHubState>
  setCollecting: (collecting: boolean) => Promise<ElectronIOTraceHubState>
  subscribe: (tracks: IoTraceTrackSelection) => Promise<{ messages: ElectronTraceFeedMessage[], traceClock: string }>
  setTracks: (tracks: IoTraceTrackSelection) => Promise<void>
  unsubscribe: () => Promise<void>
  onFeed: (listener: (messages: ElectronTraceFeedMessage[]) => void) => () => void
  onWanted: (listener: (tracks: IoTraceTrackSelection) => void) => () => void
  onResync: (listener: () => void) => () => void
}

export interface HostIoTrace {
  recording: HostIoTraceRecording
  hub: HostIoTraceHub
}

/** Trace views (`devtools/io-tracer`) and every window that emits trace records. */
export function useHostIoTrace(): HostIoTrace {
  const host = initializeHostContext()
  const recordingGet = defineInvoke(host.context, kirieRecordingGet)
  const recordingSetEnabled = defineInvoke(host.context, kirieRecordingSetEnabled)
  const hubEmit = defineInvoke(host.context, kirieHubEmit)
  const hubPing = defineInvoke(host.context, kirieHubPing)
  const hubGet = defineInvoke(host.context, kirieHubGet)
  const hubSetCollecting = defineInvoke(host.context, kirieHubSetCollecting)
  const hubSubscribe = defineInvoke(host.context, kirieHubSubscribe)
  const hubSetTracks = defineInvoke(host.context, kirieHubSetTracks)
  const hubUnsubscribe = defineInvoke(host.context, kirieHubUnsubscribe)

  return {
    recording: {
      get: () => recordingGet({}),
      setEnabled: enabled => recordingSetEnabled({ enabled }),
      onChanged: listener => host.context.on(ioTraceRecordingChanged, ({ body }) => {
        if (body)
          listener(body)
      }),
    },
    hub: {
      emit: async (records) => {
        await hubEmit({ records })
      },
      ping: () => hubPing({}),
      get: () => hubGet({}),
      setCollecting: collecting => hubSetCollecting({ collecting }),
      subscribe: tracks => hubSubscribe({ tracks }),
      setTracks: async (tracks) => {
        await hubSetTracks({ tracks })
      },
      unsubscribe: async () => {
        await hubUnsubscribe({})
      },
      onFeed: listener => host.context.on(ioTraceHubFeed, ({ body }) => {
        if (body)
          listener(body)
      }),
      onWanted: listener => host.context.on(ioTraceHubWanted, ({ body }) => {
        if (body)
          listener(body.tracks)
      }),
      onResync: listener => host.context.on(ioTraceHubResync, () => {
        listener()
      }),
    },
  }
}
