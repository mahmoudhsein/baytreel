import { afterEach, describe, expect, it } from 'vitest'
import { detectLocale, i18n, setLocale } from '../index'
import en from '../locales/en.json'
import ar from '../locales/ar.json'
import fr from '../locales/fr.json'

function keysOf(obj: object, prefix = ''): string[] {
  return Object.entries(obj).flatMap(([key, value]) =>
    typeof value === 'object' && value !== null
      ? keysOf(value, `${prefix}${key}.`)
      : [`${prefix}${key}`],
  )
}

describe('i18n', () => {
  afterEach(() => {
    localStorage.clear()
    setLocale('en')
  })

  it('switches to Arabic with right-to-left layout', () => {
    setLocale('ar')

    expect(i18n.global.locale.value).toBe('ar')
    expect(document.documentElement.dir).toBe('rtl')
    expect(document.documentElement.lang).toBe('ar')
  })

  it('uses left-to-right layout for French', () => {
    setLocale('ar')
    setLocale('fr')

    expect(document.documentElement.dir).toBe('ltr')
    expect(document.documentElement.lang).toBe('fr')
  })

  it('remembers the chosen language', () => {
    setLocale('fr')

    expect(detectLocale()).toBe('fr')
  })

  it('has the same message keys in every language', () => {
    const expected = keysOf(en).sort()
    expect(keysOf(ar).sort()).toEqual(expected)
    expect(keysOf(fr).sort()).toEqual(expected)
  })
})
