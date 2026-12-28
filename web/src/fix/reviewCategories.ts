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

/**
 * A business topic collects related checks without changing their individual finding kinds or review routes.
 * Broad AI findings are kept together rather than classified by the field of a single example.
 */
export const reviewTopics = [
  {
    id: 'pricing',
    icon: 'tag',
    checks: ['deal_type_price', 'price_per_sqm', 'instalment_price', 'price_outlier', 'price_vs_text', 'starting_price', 'ai_rent_period'],
  },
  {
    id: 'information_conflicts',
    icon: 'alert',
    checks: ['ai_mismatch', 'area_vs_text', 'counts_vs_text', 'location_vs_title', 'type_vs_title', 'details_contradict', 'fact_conflict', 'language_mismatch'],
  },
  { id: 'duplicates', icon: 'copy', checks: ['duplicate_ref', 'near_duplicate'] },
  { id: 'missing_information', icon: 'list', checks: ['missing_field', 'detail_in_text', 'ai_missing_detail'] },
  { id: 'spelling', icon: 'text', checks: ['known_typo', 'ai_typo'] },
  { id: 'writing_format', icon: 'text', checks: ['title_format', 'text_wording', 'size_format'] },
] as const satisfies readonly { id: string; icon: IconName; checks: readonly string[] }[]

type TopicDefinition = (typeof reviewTopics)[number]

export interface ReviewTopic {
  id: string
  family: TopicDefinition | null
  groups: IssueGroup[]
  /** Number of open findings, not distinct listings: one listing can have several findings. */
  count: number
}

/** Input is already filtered by category, confidence and skip status, and sorted by impact. */
export function groupReviewTopics(groups: readonly IssueGroup[]): ReviewTopic[] {
  const topics = new Map<string, ReviewTopic>()
  for (const group of groups) {
    const family = reviewTopics.find((topic) => (topic.checks as readonly string[]).includes(group.checkCode)) ?? null
    const id = family?.id ?? `check-${group.checkCode}`
    let topic = topics.get(id)
    if (!topic) {
      topic = { id, family, groups: [], count: 0 }
      topics.set(id, topic)
    }
    topic.groups.push(group)
    topic.count += group.count
  }
  return [...topics.values()]
}
