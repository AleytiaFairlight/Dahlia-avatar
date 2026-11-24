import { beforeEach, describe, expect, it, vi } from 'vitest'

import { useDevicePermissions } from './use-device-permissions'

const mocks = vi.hoisted(() => ({
  refresh: vi.fn<() => Promise<string>>(),
  register: vi.fn<(binding: unknown) => Promise<{ ok: boolean }>>(),
  unregister: vi.fn<() => Promise<void>>(),
}))

// The host owns the microphone permission and the global shortcut driver. The
// doubles answer for both, so each test controls what the host reports.
vi.mock('@proj-airi/stage-host-context', () => ({
  useHostMicrophonePermission: () => ({ refresh: mocks.refresh }),
}))

vi.mock('../host-context/global-shortcuts', () => ({
  useHostGlobalShortcuts: () => ({
    register: mocks.register,
    unregister: mocks.unregister,
    list: vi.fn(async () => []),
    onTriggered: vi.fn(() => () => {}),
  }),
}))

function onPlatform(userAgent: string) {
  vi.stubGlobal('navigator', { userAgent })
}

const macOS = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 15_0) AppleWebKit/537.36 Chrome/120.0.0'
const windows = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0.0'
const linux = 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 Chrome/120.0.0'

describe('useDevicePermissions', () => {
  beforeEach(() => {
    vi.unstubAllGlobals()
    mocks.refresh.mockReset()
    mocks.register.mockReset()
    mocks.unregister.mockReset()
    mocks.refresh.mockResolvedValue('not-determined')
    mocks.register.mockResolvedValue({ ok: true })
    mocks.unregister.mockResolvedValue(undefined)
    localStorage.clear()
  })

  it('lists the microphone on every platform and accessibility on macOS', () => {
    onPlatform(macOS)
    expect(useDevicePermissions().map(permission => permission.id)).toEqual(['microphone', 'accessibility'])
    onPlatform(windows)
    expect(useDevicePermissions().map(permission => permission.id)).toEqual(['microphone'])
    onPlatform(linux)
    expect(useDevicePermissions().map(permission => permission.id)).toEqual(['microphone'])
  })

  it('reads the microphone state from the host and re-reads it on request', async () => {
    onPlatform(windows)
    mocks.refresh.mockResolvedValue('denied')
    const [microphone] = useDevicePermissions()

    expect(await microphone.check()).toBe('denied')
    await microphone.request()
    expect(mocks.refresh).toHaveBeenCalledTimes(2)
  })

  it('maps a not-determined microphone to not-determined', async () => {
    onPlatform(linux)
    mocks.refresh.mockResolvedValue('not-determined')
    const [microphone] = useDevicePermissions()

    expect(await microphone.check()).toBe('not-determined')
  })

  it('probes accessibility with a try registration and removes it again', async () => {
    onPlatform(macOS)
    const accessibility = useDevicePermissions().find(permission => permission.id === 'accessibility')!

    expect(await accessibility.check()).toBe('granted')
    expect(mocks.register).toHaveBeenCalledOnce()
    expect(mocks.unregister).toHaveBeenCalledOnce()

    mocks.register.mockResolvedValue({ ok: false })
    expect(await accessibility.check()).toBe('not-determined')
  })

  it('shows the Push to Talk shortcut on the accessibility step', () => {
    onPlatform(macOS)
    const accessibility = useDevicePermissions().find(permission => permission.id === 'accessibility')!

    expect(accessibility.shortcutKeys?.()).toEqual(['Ctrl', 'Shift', 'Space'])
  })
})
