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
  'office',
  'shop',
  'showroom',
  'restaurant',
]

const PROPERTY_TYPES = [
  'apartment',
  'duplex',
  'triplex',
  'penthouse',
  'studio',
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
  'restaurant',
  'hotel',
  'farm',
  'other',
]

const HIDDEN = ['condition']

/** The vertical's property type: the attribute, or the first type named in the site's category. */
export function propertyType(
  attributes: Record<string, unknown>,
  category: string | null,
): string | null {
  const type = attributes.property_type
  if (typeof type === 'string' && type) return type
  const text = (category ?? '').toLowerCase()
  return PROPERTY_TYPES.find((t) => text.includes(t)) ?? null
}

export function factNames(attributes: Record<string, unknown>, category: string | null): string[] {
  const type = propertyType(attributes, category)
  const main = ['property_type', 'bedrooms', 'bathrooms', 'size_sqm']
  if (type !== null && ON_A_FLOOR.includes(type)) main.push('floor')
  const others = Object.keys(attributes).filter(
    (k) => !main.includes(k) && !HIDDEN.includes(k) && (k !== 'floor' || attributes.floor != null),
  )
  return [...main, ...others]
}
