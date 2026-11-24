import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import { page } from 'vitest/browser'
import { createI18n } from 'vue-i18n'

import DahliaQuickChat from './dahlia-quick-chat.vue'

const quickChat = vi.hoisted(() => vi.fn())

vi.mock('../../dahlia-host', () => ({
  dahliaHostInvoke: quickChat,
}))

vi.mock('../components/InteractiveArea.vue', () => ({
  default: { name: 'InteractiveArea', template: '<div data-testid="quick-chat-area-stub" />' },
}))

async function renderPage() {
  const pinia = createPinia()
  setActivePinia(pinia)
  const screen = await render(DahliaQuickChat, {
    global: {
      plugins: [
        pinia,
        createI18n({ legacy: false, locale: 'en', messages: { en: {} }, missingWarn: false, fallbackWarn: false }),
      ],
    },
  })
  onTestFinished(() => screen.unmount())
}

describe('dahliaQuickChat', () => {
  beforeEach(() => {
    quickChat.mockReset()
    quickChat.mockResolvedValue(undefined)
  })

  it('asks the host for the pin state when it mounts', async () => {
    await renderPage()

    await expect.element(page.getByTestId('dahlia-quick-chat')).toBeVisible()
    await expect.poll(() => quickChat.mock.calls.length).toBeGreaterThan(0)
    expect(quickChat).toHaveBeenCalledWith('dahlia:quick-chat', { op: 'pinned' })
  })

  it('reflects the pin state the host answers', async () => {
    quickChat.mockResolvedValue(true)
    await renderPage()

    const pin = page.getByTestId('dahlia-quick-chat-pin')
    await expect.element(pin).toBeVisible()
    await expect.poll(() => pin.element().getAttribute('aria-pressed')).toBe('true')
  })

  it('toggles the pin through the host', async () => {
    await renderPage()

    const pin = page.getByTestId('dahlia-quick-chat-pin')
    await expect.element(pin).toBeVisible()

    quickChat.mockResolvedValueOnce(true)
    await pin.click()

    expect(quickChat).toHaveBeenCalledWith('dahlia:quick-chat', { op: 'pin' })
    await expect.poll(() => pin.element().getAttribute('aria-pressed')).toBe('true')
  })

  it('opens the full chat and closes itself through the host', async () => {
    await renderPage()

    await page.getByRole('button', { name: 'tamagotchi.stage.quick-chat.full' }).click()
    expect(quickChat).toHaveBeenCalledWith('dahlia:quick-chat', { op: 'full' })

    await page.getByRole('button', { name: 'tamagotchi.stage.quick-chat.close' }).click()
    expect(quickChat).toHaveBeenCalledWith('dahlia:quick-chat', { op: 'hide' })
  })
})
