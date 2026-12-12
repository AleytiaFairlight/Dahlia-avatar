import { describe, expect, it } from 'vitest'

import { isStageLoading } from './stage-loading'

describe('isStageLoading', () => {
  it('waits while the model of the Stage is not resolved or not mounted', () => {
    expect(isStageLoading({ componentState: 'pending', stageModelRenderer: undefined, hasRenderError: false })).toBe(true)
    expect(isStageLoading({ componentState: 'loading', stageModelRenderer: 'vrm', hasRenderError: false })).toBe(true)
  })

  it('stops when the Stage mounts or reports an error', () => {
    expect(isStageLoading({ componentState: 'mounted', stageModelRenderer: 'vrm', hasRenderError: false })).toBe(false)
    expect(isStageLoading({ componentState: 'loading', stageModelRenderer: 'vrm', hasRenderError: true })).toBe(false)
  })

  // ROOT CAUSE: a synchronized card can name a model this device cannot get, so the
  // renderer is `disabled` and the Stage shows a select-a-model prompt. A disabled Stage
  // never reaches `mounted`, so the loading overlay covered that prompt forever.
  it('stops when the Stage has no model to load', () => {
    expect(isStageLoading({ componentState: 'pending', stageModelRenderer: 'disabled', hasRenderError: false })).toBe(false)
  })
})
