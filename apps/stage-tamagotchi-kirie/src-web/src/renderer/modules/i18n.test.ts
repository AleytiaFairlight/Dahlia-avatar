import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

// Dahlia: the i18n module must keep the document language on the resolved UI
// locale. Chromium picks the fallback font for CJK text from it, so the OS
// language must not choose the font. `useLanguage` keeps it updated later;
// this covers the initial sync at module load.
const stored = new Map<string, string>()

vi.stubGlobal('localStorage', {
  getItem: (key: string) => stored.get(key) ?? null,
  setItem: (key: string, value: string) => void stored.set(key, value),
  removeItem: (key: string) => void stored.delete(key),
  clear: () => stored.clear(),
})

describe('renderer i18n module', () => {
  beforeEach(() => {
    vi.resetModules()
    stored.clear()
    document.documentElement.lang = ''
  })

  afterEach(() => {
    document.documentElement.lang = ''
  })

  it('sets the document language to the resolved UI locale on load', async () => {
    const { i18n } = await import('./i18n')

    const locale = String(i18n.global.locale.value)
    expect(locale).not.toBe('')
    expect(document.documentElement.lang).toBe(locale)
  })

  it('follows the stored language setting', async () => {
    stored.set('settings/language', 'ja')

    const { i18n } = await import('./i18n')

    expect(String(i18n.global.locale.value)).toBe('ja')
    expect(document.documentElement.lang).toBe('ja')
  })
})
