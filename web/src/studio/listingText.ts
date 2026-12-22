import type { Draft } from '@/api/studio'

/** The parts of vue-i18n these helpers use, so both useI18n() and i18n.global fit. */
type Translate = (key: string, params?: Record<string, unknown>) => string

const num = (v: unknown) => (typeof v === 'number' || (typeof v === 'string' && v !== '') ? String(v) : '')

/**
 * The listing as plain text for one language, ready to paste into the agency's site or a message: the title, the facts
 * the draft has (never invented ones), then the description. Labels follow the app's language (`t`).
 */
export function listingText(draft: Draft, language: 'en' | 'ar', t: Translate): string {
  const a = draft.attributes
  const facts: string[] = []
  const add = (label: string, value: string) => value && facts.push(`${t(label)}: ${value}`)
  if (draft.dealType) add('studio.draft.dealType', t(`studio.draft.${draft.dealType}`))
  add('studio.draft.category', draft.category ?? '')
  add('studio.draft.location', draft.location ?? '')
  if (draft.priceAmount != null) add('studio.draft.price', draft.priceAmount.toLocaleString('en-US'))
  add('studio.draft.bedrooms', num(a.bedrooms))
  add('studio.draft.bathrooms', num(a.bathrooms))
  add('studio.draft.size', num(a.size_sqm))
  add('studio.draft.floor', num(a.floor))
  add('studio.draft.payment', typeof a.payment_terms === 'string' ? a.payment_terms : '')
  const title = (language === 'ar' ? draft.titleAr : draft.title) ?? ''
  const description = (language === 'ar' ? draft.descriptionAr : draft.descriptionEn) ?? ''
  return [title, facts.join('\n'), description].filter((part) => part.trim() !== '').join('\n\n')
}

/** Spreadsheet programs run text that starts with one of these as a formula; a leading quote keeps it text. */
function cell(value: unknown): string {
  let text = value === null || value === undefined ? '' : String(value)
  if (/^[=+\-@\t\r]/.test(text)) text = `'${text}`
  return /[",\n\r]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text
}

export const csvColumns = [
  'deal_type',
  'category',
  'location',
  'price_usd',
  'bedrooms',
  'bathrooms',
  'size_sqm',
  'floor',
  'payment_terms',
  'title_en',
  'title_ar',
  'description_en',
  'description_ar',
] as const

/** One header row and one listing row with fixed columns; each agency's own column layout comes with templates later. */
export function listingCsv(draft: Draft): string {
  const a = draft.attributes
  const row: Record<(typeof csvColumns)[number], unknown> = {
    deal_type: draft.dealType,
    category: draft.category,
    location: draft.location,
    price_usd: draft.priceAmount,
    bedrooms: a.bedrooms,
    bathrooms: a.bathrooms,
    size_sqm: a.size_sqm,
    floor: a.floor,
    payment_terms: a.payment_terms,
    title_en: draft.title,
    title_ar: draft.titleAr,
    description_en: draft.descriptionEn,
    description_ar: draft.descriptionAr,
  }
  return `${csvColumns.join(',')}\r\n${csvColumns.map((c) => cell(row[c])).join(',')}\r\n`
}
