import type { AudioWindow } from '@proj-airi/pipelines-audio'

import type { SileroVadModel } from './silero-vad-model'

import { defineInvoke } from '@moeru/eventa'
import { createContext } from '@moeru/eventa/adapters/webworkers'

import { closeSileroVad, scoreSileroVadWindow } from './silero-vad-events'

export interface SileroVadOptions {
  /**
   * The Worker that runs the model. It must serve the Silero VAD events of `silero-vad-events`.
   *
   * @default A new Silero VAD Worker
   */
  readonly worker?: Worker
}

/** What voice input and the voice check score windows with. */
export interface VadDetector {
  /** The speech probability of one window, from 0 to 1. */
  score: (window: AudioWindow, signal: AbortSignal) => Promise<number>
  /** Releases the model. Repeated calls share completion. */
  close: () => Promise<void>
}

/**
 * Scores 32 ms windows with Silero VAD in a Worker of its own, so model inference does not run on the main thread.
 *
 * The Worker starts to load the model when this object is created, and `close` ends the Worker. Speech admission and
 * recording remain outside the model. When the Worker fails, every pending and later score rejects.
 */
export class SileroVad implements VadDetector {
  private readonly worker: Worker
  private readonly scoreWindow
  private readonly closeModel
  private closing: Promise<void> | undefined

  constructor(options: SileroVadOptions = {}) {
    this.worker = options.worker ?? new Worker(new URL('./silero-vad.worker.ts', import.meta.url), { type: 'module' })
    const { context } = createContext(this.worker)
    this.scoreWindow = defineInvoke(context, scoreSileroVadWindow)
    this.closeModel = defineInvoke(context, closeSileroVad)
  }

  /** The speech probability of one window, from 0 to 1. The signal also cancels the window in the Worker. */
  async score(window: AudioWindow, signal: AbortSignal): Promise<number> {
    signal.throwIfAborted()
    if (this.closing)
      throw new Error('VAD model is closed')
    return await this.scoreWindow({ samples: averageChannels(window), reset: window.discontinuity }, { signal })
  }

  /** Waits for the windows that the Worker already has, releases the model, and ends the Worker. Repeated calls share completion. */
  close(): Promise<void> {
    // A failed Worker cannot answer the close request. Terminating it releases the model too.
    this.closing ??= this.closeModel().catch(() => {}).finally(() => this.worker.terminate())
    return this.closing
  }
}

/** The model reads one channel, so the channels are averaged before the copy to the Worker. */
function averageChannels(window: AudioWindow): Float32Array {
  if (window.sampleRate !== 16000 || window.channels[0]?.length !== 512)
    throw new Error('Silero VAD requires 512 samples at 16 kHz')
  const samples = new Float32Array(512)
  for (const channel of window.channels) {
    for (let index = 0; index < samples.length; index++)
      samples[index] += channel[index] / window.channels.length
  }
  return samples
}

/**
 * The model on this thread, for pages whose Worker scripts cannot load: an opaque origin such as
 * Kirie's `res://` or `file://` rejects `new Worker` with "cannot be accessed from origin 'null'".
 * Inference of each window runs here instead of in a Worker of its own.
 */
export class MainThreadSileroVad implements VadDetector {
  private closing = false

  constructor(private readonly model: Pick<SileroVadModel, 'score' | 'close'>) {}

  /** The speech probability of one window, from 0 to 1. Windows score in call order, as in the Worker. */
  async score(window: AudioWindow, signal: AbortSignal): Promise<number> {
    signal.throwIfAborted()
    if (this.closing)
      throw new Error('VAD model is closed')
    return await this.model.score(averageChannels(window), window.discontinuity, signal)
  }

  /** Waits for the windows already scored, then releases the model. Repeated calls share completion. */
  async close(): Promise<void> {
    this.closing = true
    await this.model.close()
  }
}

/**
 * Scores windows with a Silero VAD Worker, or with the model on this thread where a Worker script
 * cannot load (Kirie's `res://`, `file://`). The fallback loads the model lazily, like the Worker does.
 */
export async function createSileroVad(options: SileroVadOptions = {}): Promise<VadDetector> {
  let workerError: unknown
  try {
    return new SileroVad(options)
  }
  catch (error) {
    if (options.worker)
      throw error
    workerError = error
  }
  try {
    const { SileroVadModel } = await import('./silero-vad-model')
    return new MainThreadSileroVad(new SileroVadModel())
  }
  catch {
    throw workerError
  }
}
