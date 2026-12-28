import { describe, expect, it } from 'vitest'
import { reviewCategories, reviewCategoryFor, reviewSelection, reviewTopics, groupReviewTopics, groupsForReviewTopic, reviewTopicId, reviewGroupKey } from '../reviewCategories'
import type { ReviewCategory } from '../reviewCategories'
import type { IssueGroup } from '@/api/fix'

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

  it('only restores valid business categories from URLs, ignoring old confidence filters', () => {
    expect(reviewSelection({ category: 'content', confidence: 'sure', unrelated: true })).toEqual({
      category: 'content',
    })
    expect(reviewSelection({ category: 'bogus', confidence: ['sure'] })).toEqual({})
  })
})

describe('business issue topics', () => {
  const issue = (checkCode: string, kind: IssueGroup['kind'] = 'verify', count = 1): IssueGroup => ({
    checkCode, kind, severity: 'serious', count, listings: 1,
    example: {
      findingId: checkCode + kind, listingId: 'shared-listing', listingRef: null, listingTitle: null,
      photoUrl: null, field: 'attributes.bedrooms', currentValue: '4', suggestedValue: kind === 'verify' ? null : '3', params: {},
    },
    bulk: { mode: 'never', unlocked: false, count: 0, sampleDecided: 0, sampleApproved: 0, sampleNeeded: 0 },
  })

  it('maps related checks to one topic without mixing business categories or double-mapping a check', () => {
    const seen = new Set<string>()
    for (const topic of reviewTopics) {
      const categories = new Set(topic.checks.map((checkCode) => reviewCategoryFor(issue(checkCode))))
      expect(categories.size).toBe(1)
      for (const code of topic.checks) {
        expect(seen.has(code)).toBe(false)
        seen.add(code)
      }
    }
    expect(seen.size).toBe(25)
  })

  it('resolves every family and every kind of a standalone check without widening explicit route scopes', () => {
    const groups = [
      ...reviewTopics.flatMap((topic) => topic.checks.map((code) => issue(code))),
      issue('shared_cover_photo', 'likely', 127),
      issue('shared_cover_photo', 'verify', 30),
      issue('ref_mismatch'),
      issue('possibly_outdated'),
    ]
    for (const topic of groupReviewTopics(groups)) {
      const category = reviewCategoryFor(topic.groups[0]!)
      expect(groupsForReviewTopic(groups, topic.id, category)).toEqual(topic.groups)
      const selected = [...topic.groups].reverse().map(reviewGroupKey)
      expect(groupsForReviewTopic(groups, topic.id, category, selected)).toEqual([...topic.groups].reverse())
      expect(groupsForReviewTopic(groups, topic.id, category, [])).toEqual([])
    }
    expect(reviewTopicId('shared_cover_photo')).toBe('check-shared_cover_photo')
    expect(reviewTopicId('ref_mismatch')).not.toBe(reviewTopicId('possibly_outdated'))
    const scoped = groupsForReviewTopic(groups, 'check-shared_cover_photo', 'media', [
      'verify:shared_cover_photo', 'verify:ref_mismatch', 'likely:shared_cover_photo',
    ])
    expect(scoped.map(reviewGroupKey)).toEqual(['verify:shared_cover_photo', 'likely:shared_cover_photo'])
    expect(groupsForReviewTopic(groups, 'check-shared_cover_photo', 'accuracy')).toEqual([])
    expect(groupsForReviewTopic(groups, 'unknown-topic')).toEqual([])
  })

  it('keeps every original group and counts open findings rather than distinct listings', () => {
    const groups = [
      issue('counts_vs_text', 'verify', 20),
      issue('ai_mismatch', 'likely', 15),
      issue('vague_location', 'verify', 3),
      issue('price_outlier', 'verify', 4),
      issue('price_vs_text', 'likely', 2),
      issue('ai_mismatch', 'verify', 1),
      issue('new_code', 'verify', 2),
      issue('new_code', 'likely', 3),
    ]
    const topics = groupReviewTopics(groups)
    expect(topics.map(({ id, count }) => [id, count])).toEqual([
      ['information_conflicts', 36], ['check-vague_location', 3], ['pricing', 6], ['check-new_code', 5],
    ])
    expect(topics[0]?.groups).toEqual([groups[0], groups[1], groups[5]])
    expect(topics.flatMap((topic) => topic.groups)).toHaveLength(groups.length)
    expect(topics.reduce((sum, topic) => sum + topic.count, 0)).toBe(groups.reduce((sum, group) => sum + group.count, 0))
    expect(groupReviewTopics([groups[1]!])[0]?.id).toBe('information_conflicts')
  })
})
