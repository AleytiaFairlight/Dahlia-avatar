import { beforeEach, describe, expect, it, vi } from 'vitest'

import {
  ioTraceHubFeed,
  ioTraceHubResync,
  ioTraceHubWanted,
  ioTraceRecordingChanged,
} from '../../shared/eventa/io-trace'
import { useHostIoTrace } from './io-trace'

const invoke = vi.hoisted(() => vi.fn())
const listeners = vi.hoisted(() => new Map<object, (event: { body?: unknown }) => void>())

vi.mock('@moeru/eventa', async (importOriginal) => {
  const original = await importOriginal<typeof import('@moeru/eventa')>()
  return {
    ...original,
    defineInvoke: (_context: unknown, event: { sendEvent: { id: string } }) => {
      return (...args: unknown[]) => invoke(event.sendEvent.id, ...args)
    },
  }
})

vi.mock('./owner', () => ({
  initializeHostContext: () => ({
    context: {
      on: (event: object, listener: (event: { body?: unknown }) => void) => {
        listeners.set(event, listener)
        return () => listeners.delete(event)
      },
    },
  }),
}))

describe('kirie host io-trace', () => {
  beforeEach(() => {
    invoke.mockReset().mockResolvedValue(undefined)
    listeners.clear()
  })

  it('drives the recording switch on the base channel ids', async () => {
    const trace = useHostIoTrace()

    await trace.recording.get()
    await trace.recording.setEnabled(true)

    expect(invoke).toHaveBeenNthCalledWith(1, 'eventa:invoke:electron:io-trace-recording:get-send', {})
    expect(invoke).toHaveBeenNthCalledWith(2, 'eventa:invoke:electron:io-trace-recording:set-enabled-send', { enabled: true })
  })

  it('relays recording changes with a body', () => {
    const listener = vi.fn()
    useHostIoTrace().recording.onChanged(listener)

    listeners.get(ioTraceRecordingChanged)?.({ body: { directory: '', enabled: true } })
    listeners.get(ioTraceRecordingChanged)?.({})

    expect(listener).toHaveBeenCalledTimes(1)
  })

  it('drives the hub on the base channel ids', async () => {
    const trace = useHostIoTrace()

    await trace.hub.emit([{ kind: 'test' }])
    await trace.hub.ping()
    await trace.hub.get()
    await trace.hub.setCollecting(true)
    await trace.hub.subscribe('*')
    await trace.hub.setTracks(['a/b'])
    await trace.hub.unsubscribe()

    expect(invoke).toHaveBeenNthCalledWith(1, 'eventa:invoke:electron:io-trace-hub:emit-send', { records: [{ kind: 'test' }] })
    expect(invoke).toHaveBeenNthCalledWith(2, 'eventa:invoke:electron:io-trace-hub:ping-send', {})
    expect(invoke).toHaveBeenNthCalledWith(3, 'eventa:invoke:electron:io-trace-hub:get-send', {})
    expect(invoke).toHaveBeenNthCalledWith(4, 'eventa:invoke:electron:io-trace-hub:set-collecting-send', { collecting: true })
    expect(invoke).toHaveBeenNthCalledWith(5, 'eventa:invoke:electron:io-trace-hub:subscribe-send', { tracks: '*' })
    expect(invoke).toHaveBeenNthCalledWith(6, 'eventa:invoke:electron:io-trace-hub:set-tracks-send', { tracks: ['a/b'] })
    expect(invoke).toHaveBeenNthCalledWith(7, 'eventa:invoke:electron:io-trace-hub:unsubscribe-send', {})
  })

  it('relays hub feed, wanted tracks, and resync', () => {
    const trace = useHostIoTrace()
    const onFeed = vi.fn()
    const onWanted = vi.fn()
    const onResync = vi.fn()
    trace.hub.onFeed(onFeed)
    trace.hub.onWanted(onWanted)
    trace.hub.onResync(onResync)

    listeners.get(ioTraceHubFeed)?.({ body: [{ kind: 'record' }] })
    listeners.get(ioTraceHubWanted)?.({ body: { tracks: ['a/b'] } })
    listeners.get(ioTraceHubResync)?.({})

    expect(onFeed).toHaveBeenCalledWith([{ kind: 'record' }])
    expect(onWanted).toHaveBeenCalledWith(['a/b'])
    expect(onResync).toHaveBeenCalledOnce()
  })
})
