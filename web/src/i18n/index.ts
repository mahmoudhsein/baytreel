import { createI18n } from 'vue-i18n'
import en from './locales/en.json'
import ar from './locales/ar.json'
import fr from './locales/fr.json'

export type AppLocale = 'en' | 'ar' | 'fr'

export const SUPPORTED_LOCALES: readonly AppLocale[] = ['en', 'ar', 'fr']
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

export const i18n = createI18n({
  legacy: false,
  locale: 'en' as AppLocale,
  fallbackLocale: 'en',
  messages: { en, ar, fr },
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
