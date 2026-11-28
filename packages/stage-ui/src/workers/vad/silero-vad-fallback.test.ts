import { afterEach, describe, expect, it, vi } from 'vitest'

import type { AudioWindow } from '@proj-airi/pipelines-audio'

import { createSileroVad, MainThreadSileroVad } from './silero-vad'

function windowOf(value: number): AudioWindow {
  return { range: { sourceId: 'test', startFrame: 0, endFrame: 512 }, sampleRate: 16000, channels: [new Float32Array(512).fill(value), new Float32Array(512).fill(value * 3)], discontinuity: false }
}

describe('silero vad main-thread fallback', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.resetModules()
  })

  it('scores averaged channels with the model and closes it', async () => {
    const calls: Array<{ samples: Float32Array, reset: boolean }> = []
    let closed = 0
    const vad = new MainThreadSileroVad({
      score: async (samples, reset) => {
        calls.push({ samples, reset })
        return 0.75
      },
      close: async () => {
        closed++
      },
    })
    const abort = new AbortController()
    await expect(vad.score(windowOf(1), abort.signal)).resolves.toBe(0.75)
    // The two channels (1 and 3) are averaged to 2.
    expect(calls).toHaveLength(1)
    expect(calls[0]!.reset).toBe(false)
    expect(calls[0]!.samples).toHaveLength(512)
    expect(calls[0]!.samples[0]).toBe(2)
    await vad.close()
    expect(closed).toBe(1)
    await expect(vad.score(windowOf(1), abort.signal)).rejects.toThrow('VAD model is closed')
  })

  it('rejects windows that are not 512 samples at 16 kHz', async () => {
    const vad = new MainThreadSileroVad({ score: async () => 0, close: async () => {} })
    const abort = new AbortController()
    await expect(vad.score({ ...windowOf(1), sampleRate: 48000 }, abort.signal)).rejects.toThrow('512 samples at 16 kHz')
  })

  it('creates the fallback when a Worker script cannot load, and keeps an explicit worker error', async () => {
    vi.stubGlobal('Worker', class {
      constructor() {
        throw new Error(`Failed to construct 'Worker': Script at 'res://src-web/dist/assets/silero-vad.worker-x.js' cannot be accessed from origin 'null'.`)
      }
    })
    vi.doMock('./silero-vad-model', () => ({
      SileroVadModel: class {
        async score() {
          return 0.5
        }

        async close() {}
      },
    }))
    const vad = await createSileroVad()
    expect(vad).toBeInstanceOf(MainThreadSileroVad)
    const abort = new AbortController()
    await expect(vad.score(windowOf(0), abort.signal)).resolves.toBe(0.5)
    await vad.close()
  })
})
