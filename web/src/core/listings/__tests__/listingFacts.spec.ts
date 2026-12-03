import { describe, expect, it } from 'vitest'
import { factNames, factRows } from '../listingFacts'

describe('listing facts', () => {
  it('shows Floor for an apartment, even when it is empty, and never Condition', () => {
    expect(factNames({ property_type: 'apartment', condition: 'new' }, null)).toEqual([
      'property_type',
      'bedrooms',
      'bathrooms',
      'size_sqm',
      'floor',
    ])
  })

  it('shows land with its land size and no rooms or Floor, also when the type comes from the category', () => {
    expect(factNames({ land_sqm: 900 }, 'Land')).toEqual(['property_type', 'land_sqm'])
  })

  it('asks a shop for no bedrooms but shows its type from the category', () => {
    expect(factNames({}, 'Shop')).toEqual(['property_type', 'bathrooms', 'size_sqm', 'floor'])
    const t = (key: string) => key
    const te = (key: string) => key === 'listings.values.property_type.shop'
    expect(factRows({}, 'Shop', t, te)[0]).toMatchObject({
      name: 'property_type',
      value: 'listings.values.property_type.shop',
    })
  })
})
