import type { Translate } from './findings'
import { PROPERTY_TYPES } from './listingFacts'

type Te = (key: string) => boolean

/**
 * How a finding's field value is shown and typed. Values come from the API as plain text in the
 * vertical's form ("108000", "rent", "apartment"); here they read as "$108,000", "Rent",
 * "Apartment". The choices and number ranges mirror the real-estate vertical's attribute schema
 * (the API's `RealEstateVertical`), which checks an edited value again before it is saved.
 */
const CHOICES: Record<string, readonly string[]> = {
  deal_type: ['sale', 'rent'],
  'attributes.property_type': PROPERTY_TYPES,
  'attributes.condition': [
    'new',
    'excellent',
    'good',
    'needs_renovation',
    'under_construction',
    'shell_and_core',
  ],
  'attributes.furnished': ['furnished', 'semi_furnished', 'unfurnished'],
}

const NUMBERS: Record<string, { min: number; max: number }> = {
  price_amount: { min: 1, max: 1_000_000_000 },
  'attributes.bedrooms': { min: 0, max: 50 },
  'attributes.bathrooms': { min: 0, max: 50 },
  'attributes.size_sqm': { min: 1, max: 1_000_000 },
  'attributes.land_sqm': { min: 1, max: 100_000_000 },
  'attributes.floor': { min: -5, max: 100 },
  'attributes.parking_spaces': { min: 0, max: 100 },
  'attributes.year_built': { min: 1800, max: 2100 },
}

export type FieldEditor =
  | { kind: 'choice'; options: { value: string; label: string }[] }
  | { kind: 'number'; min: number; max: number }
  | { kind: 'text'; multiline: boolean }

/** The label of one choice ("rent" → "Rent"), or the value itself when there are no words for it. */
function choiceLabel(field: string, value: string, t: Translate, te: Te): string {
  const key =
    field === 'deal_type'
      ? `listings.deal.${value}`
      : field === 'status'
        ? `listings.status.${value}`
        : `listings.values.${field.replace(/^attributes\./, '')}.${value}`
  return te(key) ? t(key) : value
}

export function fieldEditor(field: string, t: Translate, te: Te): FieldEditor {
  const choices = CHOICES[field]
  if (choices) {
    return {
      kind: 'choice',
      options: choices.map((value) => ({ value, label: choiceLabel(field, value, t, te) })),
    }
  }
  const range = NUMBERS[field]
  if (range) return { kind: 'number', ...range }
  return { kind: 'text', multiline: field === 'description' || field === 'title' }
}

/** A field value as people read it: prices with $ and separators, sizes in m², choices in words. */
export function displayValue(
  field: string | null,
  value: string | null,
  t: Translate,
  te: Te,
): string {
  if (value == null || value === '') return ''
  if (!field) return value
  const number = /^-?\d+(\.\d+)?$/.test(value.trim()) ? Number(value) : null
  if (field === 'price_amount' && number !== null) {
    return new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency: 'USD',
      maximumFractionDigits: 0,
    }).format(number)
  }
  if ((field === 'attributes.size_sqm' || field === 'attributes.land_sqm') && number !== null) {
    return t('listings.sqm', { n: new Intl.NumberFormat('en-US').format(number) })
  }
  if (CHOICES[field] || field === 'status') return choiceLabel(field, value, t, te)
  return value
}
