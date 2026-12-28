import { describe, expect, it } from 'vitest'
import { reviewCategories, reviewCategoryFor, reviewSelection } from '../reviewCategories'
import type { ReviewCategory } from '../reviewCategories'

describe('agency business categories', () => {
  it('prioritizes property accuracy and integrity ahead of cosmetic work', () => {
    expect(reviewCategories.map(({ id }) => id)).toEqual([
      'accuracy', 'integrity', 'completeness', 'content', 'media',
    ])
  })

  it.each([
    ['accuracy', ['deal_type_price', 'price_per_sqm', 'instalment_price', 'price_outlier', 'price_vs_text',
      'starting_price', 'ai_rent_period', 'ai_mismatch', 'area_vs_text', 'counts_vs_text', 'location_vs_title',
      'vague_location', 'type_vs_title', 'details_contradict', 'fact_conflict', 'language_mismatch']],
    ['integrity', ['duplicate_ref', 'ref_mismatch', 'near_duplicate', 'possibly_outdated']],
    ['completeness', ['missing_field', 'detail_in_text', 'ai_missing_detail']],
    ['content', ['title_format', 'known_typo', 'ai_typo', 'text_wording', 'size_format']],
    ['media', ['shared_cover_photo']],
  ] as [ReviewCategory, string[]][])('classifies all existing %s checks without using certainty', (category, codes) => {
    for (const checkCode of codes) {
      expect(reviewCategoryFor({ checkCode, severity: 'polish' })).toBe(category)
    }
  })

  it('keeps new/unrecognized codes visible with a severity-based fallback', () => {
    expect(reviewCategoryFor({ checkCode: 'new_code', severity: 'serious' })).toBe('accuracy')
    expect(reviewCategoryFor({ checkCode: 'new_code', severity: 'missing' })).toBe('completeness')
    expect(reviewCategoryFor({ checkCode: 'constructor', severity: 'polish' })).toBe('content')
  })

  it('only restores valid category and confidence filters from URLs', () => {
    expect(reviewSelection({ category: 'content', confidence: 'sure', unrelated: true })).toEqual({
      category: 'content', confidence: 'sure',
    })
    expect(reviewSelection({ category: 'bogus', confidence: ['sure'] })).toEqual({})
  })
})
