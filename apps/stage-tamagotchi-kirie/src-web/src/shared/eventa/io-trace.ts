// IO-trace recording + hub contracts (Electron `shared/eventa` io-trace
// family). The Kirie host answers these from
// `dahlia-electron-io-trace-compat.cs` (in-memory recording switch, empty hub
// backlog); ids keep the Electron names.
//
// NOTE: `@proj-airi/stage-shared/types/io-trace` and `@proj-airi/trace-kit`
// are not installed in `src-web`, so the state shapes are mirrored locally
// instead of imported. Feed messages cross opaquely as records; the typed hub
// feed is deferred with the tracer windows.

import { defineEventa, defineInvokeEventa } from '@moeru/eventa'

/** Runtime state for host-owned trace recording. Mirrors `IOTraceRecordingState`. */
export interface ElectronIOTraceRecordingState {
  directory: string
  enabled: boolean
  error?: string
  filePath?: string
}

/** Runtime state of the trace hub that the host owns. Mirrors `IOTraceHubState`. */
export interface ElectronIOTraceHubState {
  /** When true, the hub keeps recent records in memory, so a tracer window that opens later can show them. */
  collecting: boolean
  /** Number of records in the event buffer. Series points are in separate rings. */
  bufferedRecords: number
  /** JSON bytes of the event buffer. */
  bufferedBytes: number
  /** The hub drops the oldest records when the buffer has more bytes than this. */
  maxBytes: number
  /** The hub drops records that it received earlier than this many milliseconds ago. */
  maxAgeMs: number
  /** Records that arrived after the watermark of their source. */
  late: number
  /** Records that failed the schema check. */
  dropped: number
}

/** One hub feed message, crossing opaquely until the typed tracer feed lands. */
export type ElectronTraceFeedMessage = Record<string, unknown>

export const ioTraceRecordingChanged = defineEventa<ElectronIOTraceRecordingState>('eventa:event:electron:io-trace-recording:changed')
export const ioTraceRecordingGet = defineInvokeEventa<ElectronIOTraceRecordingState>('eventa:invoke:electron:io-trace-recording:get')
export const ioTraceRecordingSetEnabled = defineInvokeEventa<ElectronIOTraceRecordingState, { enabled: boolean }>('eventa:invoke:electron:io-trace-recording:set-enabled')

/**
 * Sends a batch of trace records of this window to the trace hub in the host.
 * The hub validates each record, so a bad record of one window cannot break the views of the others.
 */
export const ioTraceHubEmit = defineInvokeEventa<void, { records: unknown[] }>('eventa:invoke:electron:io-trace-hub:emit')
/** Returns the value of the hub clock now. A window pairs it with its own clock in a clock snapshot. */
export const ioTraceHubPing = defineInvokeEventa<number>('eventa:invoke:electron:io-trace-hub:ping')
export const ioTraceHubGet = defineInvokeEventa<ElectronIOTraceHubState>('eventa:invoke:electron:io-trace-hub:get')
export const ioTraceHubSetCollecting = defineInvokeEventa<ElectronIOTraceHubState, { collecting: boolean }>('eventa:invoke:electron:io-trace-hub:set-collecting')
/**
 * Returns the backlog of the hub feed, and sends each later feed message to this window as `ioTraceHubFeed`.
 * `tracks` are the track paths that the view of this window shows.
 */
export const ioTraceHubSubscribe = defineInvokeEventa<{ messages: ElectronTraceFeedMessage[], traceClock: string }, { tracks: string[] | '*' }>('eventa:invoke:electron:io-trace-hub:subscribe')
export const ioTraceHubSetTracks = defineInvokeEventa<void, { tracks: string[] | '*' }>('eventa:invoke:electron:io-trace-hub:set-tracks')
export const ioTraceHubUnsubscribe = defineInvokeEventa<void>('eventa:invoke:electron:io-trace-hub:unsubscribe')
/** Later feed messages for a subscribed window, in feed order. */
export const ioTraceHubFeed = defineEventa<ElectronTraceFeedMessage[]>('eventa:event:electron:io-trace-hub:feed')
/** The tracks that viewers show now. Each window skips costly series of other tracks. */
export const ioTraceHubWanted = defineEventa<{ tracks: string[] | '*' }>('eventa:event:electron:io-trace-hub:wanted')
/**
 * The system resumed from sleep. Monotonic clocks can stop or continue through sleep, so each window writes a clock
 * discontinuity and measures its clock again.
 */
export const ioTraceHubResync = defineEventa<void>('eventa:event:electron:io-trace-hub:resync')
