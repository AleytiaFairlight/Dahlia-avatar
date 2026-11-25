import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import { page } from 'vitest/browser'
import { createI18n } from 'vue-i18n'

import TrayChatTab from './tray-chat-tab.vue'

const openFullChat = vi.hoisted(() => vi.fn())

vi.mock('../../host-context/tray-chat', () => ({
  useHostTrayChat: () => ({ openFullChat }),
}))

vi.mock('../InteractiveArea.vue', () => ({
  default: { name: 'InteractiveArea', template: '<div data-testid="tray-chat-area-stub">chat</div>' },
}))

vi.mock('../chat-window/chat-speech-mute-button.vue', () => ({
  default: { name: 'ChatSpeechMuteButton', template: '<button data-testid="tray-chat-mute-stub">mute</button>' },
}))

async function renderTab(listeners: { onFullChatOpened?: () => void } = {}) {
  const pinia = createPinia()
  setActivePinia(pinia)
  const screen = await render(TrayChatTab, {
    props: listeners,
    global: {
      plugins: [
        pinia,
        createI18n({ legacy: false, locale: 'en', messages: { en: {} }, missingWarn: false, fallbackWarn: false }),
      ],
    },
  })
  onTestFinished(() => screen.unmount())
  return screen
}

describe('trayChatTab', () => {
  beforeEach(() => {
    openFullChat.mockReset().mockResolvedValue(undefined)
    vi.spyOn(console, 'warn').mockImplementation(() => {})
  })

  it('shows the Dahlia chat with its header controls', async () => {
    await renderTab()

    await expect.element(page.getByTestId('tray-chat-tab')).toBeVisible()
    await expect.element(page.getByTestId('tray-chat-area-stub')).toBeVisible()
    await expect.element(page.getByTestId('tray-chat-mute-stub')).toBeVisible()
    await expect.element(page.getByTestId('tray-chat-tab-open-full')).toBeVisible()
  })

  it('opens the full chat through the host and tells the shell', async () => {
    const onFullChatOpened = vi.fn()
    await renderTab({ onFullChatOpened })

    await page.getByTestId('tray-chat-tab-open-full').click()
    expect(openFullChat).toHaveBeenCalledOnce()
    await expect.poll(() => onFullChatOpened.mock.calls.length).toBe(1)
  })

  it('stays open when opening the full chat fails', async () => {
    const onFullChatOpened = vi.fn()
    openFullChat.mockRejectedValue(new Error('host is away'))
    await renderTab({ onFullChatOpened })

    await page.getByTestId('tray-chat-tab-open-full').click()
    await expect.poll(() => openFullChat.mock.calls.length).toBe(1)
    expect(onFullChatOpened).not.toHaveBeenCalled()
    await expect.element(page.getByTestId('tray-chat-tab')).toBeVisible()
  })
})
