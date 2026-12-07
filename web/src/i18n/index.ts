import { createI18n } from 'vue-i18n'
import en from './locales/en.json'
import ar from './locales/ar.json'

export type AppLocale = 'en' | 'ar'

export const SUPPORTED_LOCALES: readonly AppLocale[] = ['en', 'ar']
const RTL_LOCALES: readonly AppLocale[] = ['ar']
const STORAGE_KEY = 'baytreel.locale'

function isSupported(value: string | null | undefined): value is AppLocale {
  return !!value && (SUPPORTED_LOCALES as readonly string[]).includes(value)
}

/** Saved choice first, then the browser language, then English. */
export function detectLocale(): AppLocale {
  try {
    const saved = localStorage.getItem(STORAGE_KEY)
    if (isSupported(saved)) return saved
  } catch {
    // Storage can be unavailable (private mode); fall through to the browser language.
  }
  const browser = navigator.language?.slice(0, 2).toLowerCase()
  return isSupported(browser) ? browser : 'en'
}

/**
 * Arabic has six plural forms: zero | one | two (dual) | 3–10 | 11–99 | 100 and up. A message
 * written with six forms gets them all; one written with three keeps "zero | one | other".
 */
export function arabicPlural(choice: number, choicesLength: number): number {
  const n = Math.abs(choice)
  if (choicesLength >= 6) {
    if (n === 0) return 0
    if (n === 1) return 1
    if (n === 2) return 2
    const rest = n % 100
    if (rest >= 3 && rest <= 10) return 3
    if (rest >= 11 && rest <= 99) return 4
    return 5
  }
  if (choicesLength === 2) return n === 1 ? 0 : 1
  return n === 0 ? 0 : n === 1 ? 1 : Math.min(2, choicesLength - 1)
}

export const i18n = createI18n({
  legacy: false,
  locale: 'en' as AppLocale,
  fallbackLocale: 'en',
  messages: { en, ar },
  pluralRules: { ar: arabicPlural },
})

/** Switches the UI language and the document direction (RTL for Arabic). */
export function setLocale(locale: AppLocale): void {
  i18n.global.locale.value = locale
  document.documentElement.lang = locale
  document.documentElement.dir = RTL_LOCALES.includes(locale) ? 'rtl' : 'ltr'
  try {
    localStorage.setItem(STORAGE_KEY, locale)
  } catch {
    // Not persisting is fine; the choice still applies for this visit.
  }
}
