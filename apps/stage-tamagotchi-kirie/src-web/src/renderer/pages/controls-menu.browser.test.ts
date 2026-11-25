import { createContext, defineInvoke, defineInvokeEventa } from '@moeru/eventa'
import { beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import { page } from 'vitest/browser'

import ControlsMenuPage from './controls-menu.vue'

// Channel ids mirror the Electron main process. The shared port reuses them, so
// these doubles check the page against the contract the host will serve.
const pageMountedId = 'eventa:invoke:electron:windows:controls-menu:page-mounted'
const closedId = 'eventa:invoke:electron:windows:controls-menu:closed'

interface MenuRequest {
  anchor: { x: number, y: number, width: number, height: number }
  side: 'left' | 'right'
  align: 'start' | 'end'
}

const show = defineInvokeEventa<void, MenuRequest>('eventa:invoke:electron:windows:controls-menu:show')

const hostState = vi.hoisted(() => ({
  context: undefined as unknown as ReturnType<typeof createContext>,
  invokes: {} as Record<string, ReturnType<typeof vi.fn>>,
  setPointerPassthrough: vi.fn(),
}))

vi.mock('@proj-airi/stage-host-context', () => ({
  getHostEventaContext: () => hostState.context,
  useHostEventaInvoke: (event: { receiveEvent?: { id?: string } }) => {
    const invoke = hostState.invokes[event?.receiveEvent?.id ?? '']
    if (!invoke)
      throw new Error(`Unexpected eventa invoke: ${JSON.stringify(event)}`)
    return invoke
  },
  useHostPointerPassthrough: () => hostState.setPointerPassthrough,
}))

vi.mock('../../shared/eventa', async (importOriginal) => {
  const original = await importOriginal<Record<string, unknown>>()
  // Built inside the factory: browser-mode mocks cannot reference the
  // file's imports or constants, so the doubles resolve their own
  // `defineInvokeEventa` and repeat the channel ids literally.
  const { defineInvokeEventa: defineDouble } = await import('@moeru/eventa')
  return {
    ...original,
    electronControlsMenuShow: defineDouble<void, MenuRequest>('eventa:invoke:electron:windows:controls-menu:show'),
    electronControlsMenuPageMounted: defineDouble<void>('eventa:invoke:electron:windows:controls-menu:page-mounted'),
    electronControlsMenuClosed: defineDouble<void, string | undefined>('eventa:invoke:electron:windows:controls-menu:closed'),
  }
})

// The menu component has its own port. The page only needs its contract: the
// anchor trigger, the action choice, and the closed report.
vi.mock('../components/stage-islands/controls-island/controls-island-menu.vue', () => ({
  default: {
    name: 'ControlsIslandMenu',
    props: { open: Boolean, side: String, align: String },
    emits: ['update:open', 'action', 'closed'],
    template: `
      <div data-testid="controls-island-menu-stub">
        <slot name="trigger" />
        <button data-testid="menu-act" @click="$emit('action', 'center-main-window')">act</button>
        <button data-testid="menu-hearing" @click="$emit('action', 'open-hearing')">hearing</button>
        <button data-testid="menu-close" @click="$emit('closed')">close</button>
      </div>`,
  },
}))

const menuRequest: MenuRequest = {
  anchor: { x: 10, y: 20, width: 30, height: 40 },
  side: 'left',
  align: 'start',
}

async function renderPage() {
  const screen = await render(ControlsMenuPage)
  onTestFinished(() => screen.unmount())
}

describe('controlsMenu', () => {
  beforeEach(() => {
    hostState.context = createContext()
    hostState.invokes = {
      [`${pageMountedId}-receive`]: vi.fn(),
      [`${closedId}-receive`]: vi.fn(),
    }
    hostState.setPointerPassthrough = vi.fn(async () => {})
  })

  it('reports its mount and shows the menu the main window requests', async () => {
    await renderPage()

    await defineInvoke(hostState.context, show)(menuRequest)

    expect(hostState.invokes[`${pageMountedId}-receive`]).toHaveBeenCalled()
    expect(hostState.setPointerPassthrough).toHaveBeenCalledWith(false)
    await expect.element(page.getByTestId('controls-island-menu-stub')).toBeVisible()
    const anchor = page.getByTestId('controls-menu-anchor').element()
    expect(anchor.style.left).toBe('10px')
    expect(anchor.style.top).toBe('20px')
    expect(anchor.style.width).toBe('30px')
    expect(anchor.style.height).toBe('40px')
  })

  it('reports the chosen action when the menu closes', async () => {
    await renderPage()

    await defineInvoke(hostState.context, show)(menuRequest)
    await expect.element(page.getByTestId('controls-island-menu-stub')).toBeVisible()

    await page.getByTestId('menu-act').click()
    await page.getByTestId('menu-close').click()

    expect(hostState.invokes[`${closedId}-receive`]).toHaveBeenCalledWith('center-main-window')
  })

  it('reports the hearing action when the menu closes', async () => {
    await renderPage()

    await defineInvoke(hostState.context, show)(menuRequest)
    await expect.element(page.getByTestId('controls-island-menu-stub')).toBeVisible()

    await page.getByTestId('menu-hearing').click()
    await page.getByTestId('menu-close').click()

    expect(hostState.invokes[`${closedId}-receive`]).toHaveBeenCalledWith('open-hearing')
  })

  it('lets clicks pass through again when the window loses focus', async () => {
    await renderPage()

    await defineInvoke(hostState.context, show)(menuRequest)
    await expect.element(page.getByTestId('controls-island-menu-stub')).toBeVisible()

    window.dispatchEvent(new Event('blur'))

    await expect.poll(() => hostState.setPointerPassthrough.mock.calls.length).toBeGreaterThan(1)
    expect(hostState.setPointerPassthrough).toHaveBeenLastCalledWith(true)
  })
})
