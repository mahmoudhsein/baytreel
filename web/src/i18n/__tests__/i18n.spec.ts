import { afterEach, describe, expect, it } from 'vitest'
import { arabicPlural, detectLocale, i18n, setLocale } from '../index'
import en from '../locales/en.json'
import ar from '../locales/ar.json'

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

  it('goes back to left-to-right layout for English', () => {
    setLocale('ar')
    setLocale('en')

    expect(document.documentElement.dir).toBe('ltr')
    expect(document.documentElement.lang).toBe('en')
  })

  it('remembers the chosen language', () => {
    setLocale('ar')

    expect(detectLocale()).toBe('ar')
  })

  it('uses the Arabic dual and plural forms', () => {
    setLocale('ar')
    const t = i18n.global.t
    const rows = (n: number) => t('fix.exports.rows', { n }, n)
    expect([0, 1, 2, 3, 11, 100].map(rows)).toEqual([
      'لا تصحيحات',
      'تصحيح واحد',
      'تصحيحان',
      '3 تصحيحات',
      '11 تصحيحًا',
      '100 تصحيح',
    ])
    expect(t('fix.duplicates.groupTitle', { n: 2 }, 2)).toBe('إعلانان متشابهان')
    expect(t('listings.findingsCount', { n: 7 }, 7)).toBe('7 ملاحظات')
  })

  it('keeps zero | one | other for Arabic messages written with three forms', () => {
    expect([0, 1, 2, 11].map((n) => arabicPlural(n, 3))).toEqual([0, 1, 2, 2])
  })

  it('has the same message keys in every language', () => {
    const expected = keysOf(en).sort()
    expect(keysOf(ar).sort()).toEqual(expected)
  })
})
