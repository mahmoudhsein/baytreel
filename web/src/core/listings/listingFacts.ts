import { fieldLabel, type Translate } from './findings'

/**
 * Which facts a listing page shows. The main ones are always shown (empty ones marked) so gaps are
 * visible; Floor only for property types that sit on a floor of a building (the API's
 * `MissingFieldsRule.OnAFloor` asks for a missing floor on the same types). Condition is not shown.
 */
export const ON_A_FLOOR = [
  'apartment',
  'duplex',
  'triplex',
  'penthouse',
  'studio',
  'loft',
  'office',
  'shop',
  'showroom',
  'restaurant',
]

export const PROPERTY_TYPES = [
  'apartment',
  'duplex',
  'triplex',
  'penthouse',
  'studio',
  'loft',
  'chalet',
  'villa',
  'house',
  'townhouse',
  'land',
  'building',
  'office',
  'shop',
  'showroom',
  'warehouse',
  'factory',
  'commercial',
  'restaurant',
  'hotel',
  'farm',
  'other',
]

/** Types that have bedrooms (the API's `Re.IsResidential`: only these get a missing-bedrooms finding). */
export const RESIDENTIAL = [
  'apartment',
  'duplex',
  'triplex',
  'penthouse',
  'loft',
  'villa',
  'house',
  'townhouse',
  'chalet',
]

const HIDDEN = ['condition']

/** The vertical's property type: the attribute, or the first type named in the site's category. */
export function propertyType(
  attributes: Record<string, unknown>,
  category: string | null,
  title: string | null = null,
): string | null {
  const type = attributes.property_type
  if (typeof type === 'string' && type) return type
  const text = (category ?? '').toLowerCase()
  const fromCategory = PROPERTY_TYPES.find((t) => t !== 'commercial' && text.includes(t))
  if (fromCategory) return fromCategory
  // The title ("Warehouse for rent"), only when it names exactly one type; several are not guessed.
  const found = PROPERTY_TYPES.filter(
    (t) => t !== 'other' && t !== 'commercial' && new RegExp(`\\b${t}\\b`, 'i').test(title ?? ''),
  )
  if (found.length === 1) return found[0]!
  return text.includes('commercial') ? 'commercial' : null
}

export function factNames(
  attributes: Record<string, unknown>,
  category: string | null,
  title: string | null = null,
): string[] {
  const type = propertyType(attributes, category, title)
  // Unknown type: show everything, so gaps stay visible. Land has a land size and no rooms.
  const has = (name: string) => attributes[name] != null && attributes[name] !== ''
  const main = ['property_type']
  if (type === null || RESIDENTIAL.includes(type) || has('bedrooms')) main.push('bedrooms')
  if (type !== 'land' || has('bathrooms')) main.push('bathrooms')
  main.push(type === 'land' && !has('size_sqm') ? 'land_sqm' : 'size_sqm')
  if (type !== null && ON_A_FLOOR.includes(type)) main.push('floor')
  const others = Object.keys(attributes).filter(
    (k) => !main.includes(k) && !HIDDEN.includes(k) && (k !== 'floor' || attributes.floor != null),
  )
  return [...main, ...others]
}

export interface FactRow {
  name: string
  label: string
  /** Empty when the listing doesn't say. */
  value: string
}

/**
 * The facts a listing page shows, as label and display value. The type falls back to the one
 * named in the site's category, so "Shop" listings without a type attribute still say Shop.
 */
export function factRows(
  attributes: Record<string, unknown>,
  category: string | null,
  t: Translate,
  te: (key: string) => boolean,
  title: string | null = null,
): FactRow[] {
  return factNames(attributes, category, title).map((name) => {
    let raw = attributes[name]
    if (name === 'property_type' && (raw == null || raw === ''))
      raw = propertyType(attributes, category, title)
    let value = ''
    if (raw != null && raw !== '') {
      const key = `listings.values.${name}.${String(raw)}`
      value = te(key)
        ? t(key)
        : name === 'size_sqm' || name === 'land_sqm'
          ? t('listings.sqm', { n: raw })
          : String(raw)
    }
    return { name, label: fieldLabel(name, t, te), value }
  })
}
