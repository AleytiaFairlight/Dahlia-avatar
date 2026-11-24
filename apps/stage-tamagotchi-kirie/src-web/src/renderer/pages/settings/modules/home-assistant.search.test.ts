import { describe, expect, it, vi } from 'vitest'

import searchModule, { homeAssistantEntityOfSearchKey, homeAssistantEntitySearchKey } from './home-assistant.search'

const getConfig = vi.hoisted(() => vi.fn())
const listEntities = vi.hoisted(() => vi.fn())
const settingsState = vi.hoisted(() => ({ exposureMode: 'all' }))

vi.mock('@proj-airi/stage-host-context', () => ({
  useHostEventaInvoke: () => getConfig,
}))

vi.mock('../../../../shared/eventa/home-assistant', () => ({
  homeAssistantGetConfig: { receiveEvent: { id: 'eventa:invoke:home-assistant:get-config-receive' } },
}))

vi.mock('@proj-airi/stage-ui/stores/modules/home-assistant', () => ({
  useHomeAssistantStore: () => settingsState,
}))

vi.mock('../../../stores/tools/home-assistant', () => ({
  useTamagotchiHomeAssistantStore: () => ({ listEntities }),
}))

describe('homeAssistantSearch', () => {
  it('round-trips an entity id through its search key', () => {
    expect(homeAssistantEntityOfSearchKey(homeAssistantEntitySearchKey('light.kitchen'))).toBe('light.kitchen')
  })

  it('ignores the keys of other settings', () => {
    expect(homeAssistantEntityOfSearchKey('mcp-server:filesystem')).toBeUndefined()
    expect(homeAssistantEntityOfSearchKey(undefined)).toBeUndefined()
  })

  it('lists no devices while the grid is closed', async () => {
    getConfig.mockResolvedValue({ baseUrl: 'http://home-a.local:8123', hasToken: true })
    settingsState.exposureMode = 'all'

    const items = await searchModule.routes[0]!.items!()

    expect(items).toEqual([])
    expect(listEntities).not.toHaveBeenCalled()
  })

  it('lists no devices while the instance is unconfigured', async () => {
    getConfig.mockReset()
    listEntities.mockReset()
    getConfig.mockResolvedValue({ baseUrl: '', hasToken: false })
    settingsState.exposureMode = 'deny'

    const items = await searchModule.routes[0]!.items!()

    expect(items).toEqual([])
    expect(listEntities).not.toHaveBeenCalled()
  })

  it('lists the devices of the instance by name', async () => {
    getConfig.mockReset()
    listEntities.mockReset()
    getConfig.mockResolvedValue({ baseUrl: 'http://home-a.local:8123', hasToken: true })
    settingsState.exposureMode = 'deny'
    listEntities.mockResolvedValue([
      { entityId: 'light.kitchen', name: 'Kitchen Light' },
    ])

    const items = await searchModule.routes[0]!.items!()

    expect(items).toEqual([{ title: 'Kitchen Light', key: homeAssistantEntitySearchKey('light.kitchen') }])
  })
})
