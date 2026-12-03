import { describe, expect, it } from 'vitest'
import { factNames } from '../listingFacts'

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

  it('leaves Floor out for land, also when the type comes from the category', () => {
    expect(factNames({ land_sqm: 900 }, 'Land')).toEqual([
      'property_type',
      'bedrooms',
      'bathrooms',
      'size_sqm',
      'land_sqm',
    ])
  })
})
