import type { IssueGroup } from '@/api/fix'
import type { IconName } from '@/core/components/AppIcon.vue'
import type { ReviewTab } from '@/core/listings/findings'

/** Business impact determines the review order, independently of certainty or how a check was produced. */
export const reviewCategories = [
  { id: 'accuracy', icon: 'alert' },
  { id: 'integrity', icon: 'shield' },
  { id: 'completeness', icon: 'list' },
  { id: 'content', icon: 'text' },
  { id: 'media', icon: 'image' },
] as const satisfies readonly { id: string; icon: IconName }[]

export type ReviewCategory = (typeof reviewCategories)[number]['id']
export type ReviewConfidence = 'all' | ReviewTab
export const confidenceFilters: readonly ReviewConfidence[] = ['all', 'sure', 'likely', 'check']

const checkCategories: Record<string, ReviewCategory> = {
  deal_type_price: 'accuracy',
  price_per_sqm: 'accuracy',
  instalment_price: 'accuracy',
  price_outlier: 'accuracy',
  price_vs_text: 'accuracy',
  starting_price: 'accuracy',
  ai_rent_period: 'accuracy',
  ai_mismatch: 'accuracy',
  area_vs_text: 'accuracy',
  counts_vs_text: 'accuracy',
  location_vs_title: 'accuracy',
  vague_location: 'accuracy',
  type_vs_title: 'accuracy',
  details_contradict: 'accuracy',
  fact_conflict: 'accuracy',
  language_mismatch: 'accuracy',
  duplicate_ref: 'integrity',
  ref_mismatch: 'integrity',
  near_duplicate: 'integrity',
  possibly_outdated: 'integrity',
  missing_field: 'completeness',
  detail_in_text: 'completeness',
  ai_missing_detail: 'completeness',
  title_format: 'content',
  known_typo: 'content',
  ai_typo: 'content',
  text_wording: 'content',
  size_format: 'content', // historical findings remain readable
  shared_cover_photo: 'media',
}

/** Groups can contain several fields: classify the check once, not by its arbitrary example listing. */
export function reviewCategoryFor(group: Pick<IssueGroup, 'checkCode' | 'severity'>): ReviewCategory {
  return Object.prototype.hasOwnProperty.call(checkCategories, group.checkCode)
    ? checkCategories[group.checkCode]!
    : group.severity === 'serious'
      ? 'accuracy'
      : group.severity === 'missing'
        ? 'completeness'
        : 'content'
}

/** Return-link state is intentionally limited to these two filters. */
export function reviewSelection(query: Record<string, unknown>): {
  category?: ReviewCategory
  confidence?: ReviewConfidence
} {
  const category = reviewCategories.find(({ id }) => id === query.category)?.id
  const confidence = confidenceFilters.find((value) => value === query.confidence)
  return { ...(category ? { category } : {}), ...(confidence ? { confidence } : {}) }
}
