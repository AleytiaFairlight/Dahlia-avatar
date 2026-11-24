import { describe, expect, it } from 'vitest'

import {
  homeAssistantConfigRejections,
  homeAssistantGetConfig,
  homeAssistantRequest,
  homeAssistantSetConfig,
} from './home-assistant'

describe('home-assistant contracts', () => {
  it('keeps the Electron channel ids', () => {
    expect(homeAssistantGetConfig.sendEvent.id).toBe('eventa:invoke:home-assistant:get-config-send')
    expect(homeAssistantSetConfig.sendEvent.id).toBe('eventa:invoke:home-assistant:set-config-send')
    expect(homeAssistantRequest.sendEvent.id).toBe('eventa:invoke:home-assistant:request-send')
  })

  it('keeps the rejection messages the settings page matches', () => {
    expect(homeAssistantConfigRejections.addressChanged).toBe('The address changed. Enter the access token for the new address.')
    expect(homeAssistantConfigRejections.tokenRequired).toBe('Enter a Home Assistant access token.')
  })
})
