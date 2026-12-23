import type { Finding, FindingSeverity } from '@/api/listings'
import type { IconName } from '@/core/components/AppIcon.vue'

/** The parts of vue-i18n these helpers use, so both useI18n() and i18n.global fit. */
export type Translate = (key: string, params?: Record<string, unknown>) => string
type T = Translate
type Te = (key: string) => boolean

/**
 * What staff do about a finding: "fix" when BaytReel knows the right value (apply it), "check" when a person has to
 * look (there is no value to apply). Staff never see which check or engine found it.
 */
export type FindingAction = 'fix' | 'check'

export function findingAction(finding: Pick<Finding, 'kind' | 'suggestedValue'>): FindingAction {
  return finding.kind === 'verify' || finding.suggestedValue == null ? 'check' : 'fix'
}

/**
 * Which review tab a finding or group belongs to: "sure" (a proven fix), "likely" (a probable fix) or "check"
 * (nothing to apply: a person looks or decides). The tab says how certain BaytReel is, never which engine found it.
 */
export type ReviewTab = 'sure' | 'likely' | 'check'

export function reviewTab(finding: Pick<Finding, 'kind' | 'suggestedValue'>): ReviewTab {
  if (findingAction(finding) === 'check') return 'check'
  return finding.kind === 'confirmed' ? 'sure' : 'likely'
}

/** Checks that need a person to pick between listings, so they never get a one-size "approve". */
export const decisionChecks = ['near_duplicate', 'duplicate_ref']

export const severityOrder: Record<FindingSeverity, number> = { serious: 0, missing: 1, polish: 2 }

/** A listing field name ("attributes.size_sqm", "price_amount") in the reader's language. */
export function fieldLabel(field: string | null, t: T, te: Te): string {
  if (!field) return ''
  const name = field.replace(/^attributes\./, '')
  return te(`listings.fields.${name}`) ? t(`listings.fields.${name}`) : name
}

/**
 * One sentence saying what a check found, built from its code and params. Checks we have no words
 * for yet fall back to a generic line naming the field.
 */
export function findingMessage(finding: Finding, t: T, te: Te): string {
  const p = finding.params ?? {}
  const field = fieldLabel(finding.field, t, te)
  switch (finding.checkCode) {
    case 'deal_type_price':
      if (p.reason === 'text_supports_current' || p.reason === 'no_text_evidence') {
        return t(`findings.checks.reason_${p.reason}`, {
          deal: te(`listings.values.deal_type.${p.deal}`)
            ? t(`listings.values.deal_type.${p.deal}`)
            : (p.deal ?? ''),
        })
      }
      return t(
        finding.currentValue === 'rent'
          ? 'findings.checks.deal_type_price_rent'
          : 'findings.checks.deal_type_price_sale',
        p,
      )
    case 'missing_field':
      return finding.field === 'photos'
        ? t('findings.checks.missing_photos')
        : t('findings.checks.missing_field', { field })
    case 'title_format': {
      const problems = (p.problems ?? '')
        .split(',')
        .filter(Boolean)
        .map((code) =>
          te(`findings.titleProblems.${code}`) ? t(`findings.titleProblems.${code}`) : code,
        )
      return t('findings.checks.title_format', {
        problems: problems.join(t('findings.listSeparator')),
      })
    }
    case 'ai_mismatch':
    case 'ai_missing_detail':
    case 'detail_in_text':
      return t(
        finding.checkCode === 'ai_mismatch'
          ? 'findings.checks.ai_mismatch'
          : 'findings.checks.ai_missing_detail',
        { ...p, field, current: finding.currentValue ?? '' },
      )
    case 'counts_vs_text':
      return t(
        p.what === 'bathrooms'
          ? 'findings.checks.counts_vs_text_bathrooms'
          : 'findings.checks.counts_vs_text_bedrooms',
        p,
      )
    case 'type_vs_title': {
      const kindName = (value: string) =>
        te(`listings.values.property_type.${value}`)
          ? t(`listings.values.property_type.${value}`)
          : value
      return t('findings.checks.type_vs_title', {
        title: kindName(p.title ?? ''),
        type: kindName(p.type ?? ''),
      })
    }
    case 'price_per_sqm':
      return t(
        p.basis === 'text'
          ? 'findings.checks.price_per_sqm'
          : 'findings.checks.price_per_sqm_numbers',
        p,
      )
    case 'price_outlier':
      return t(
        p.direction === 'high'
          ? 'findings.checks.price_outlier_high'
          : 'findings.checks.price_outlier_low',
        p,
      )
    case 'details_contradict': {
      const name = (finding.field ?? '').replace(/^attributes\./, '')
      const value = finding.currentValue ?? ''
      const valueKey = `listings.values.${name}.${value}`
      return t('findings.checks.details_contradict', {
        ...p,
        field,
        current: te(valueKey) ? t(valueKey) : value,
      })
    }
    case 'language_mismatch':
      return t(
        te(`findings.checks.language_mismatch_${p.aspect}`)
          ? `findings.checks.language_mismatch_${p.aspect}`
          : 'findings.checks.language_mismatch_fact',
        p,
      )
    case 'text_wording':
      return t(`findings.checks.text_wording_${p.aspect ?? 'grammar'}`, p)
    case 'fact_conflict':
      return t('findings.checks.fact_conflict', {
        ...p,
        a: t(`findings.factSources.${p.a}`),
        b: t(`findings.factSources.${p.b}`),
      })
    case 'shared_cover_photo': {
      const head =
        p.reason === 'banner'
          ? t('findings.checks.shared_cover_photo_banner')
          : t('findings.checks.shared_cover_photo', p)
      return p.position ? `${head} ${t('findings.checks.cover_suggestion', p)}` : head
    }
    case 'near_duplicate': {
      const others = Math.max(1, Number(p.count ?? 2) - 1)
      return t(
        others === 1 ? 'findings.checks.near_duplicate_one' : 'findings.checks.near_duplicate_many',
        { n: others },
      )
    }
    default: {
      const key = `findings.checks.${finding.checkCode}`
      return te(key) ? t(key, p) : t('findings.checks.other', { field })
    }
  }
}

/** True when a finding changes a piece of a field (a word, some lines), not the whole field. */
export const isPart = (finding: Pick<Finding, 'params'>) => finding.params?.part === 'true'

const checkIcons: Record<string, IconName> = {
  deal_type_price: 'swap',
  price_per_sqm: 'tag',
  instalment_price: 'tag',
  price_outlier: 'tag',
  price_vs_text: 'tag',
  starting_price: 'tag',
  missing_field: 'list',
  detail_in_text: 'list',
  ai_missing_detail: 'list',
  title_format: 'text',
  known_typo: 'text',
  ai_typo: 'text',
  type_vs_title: 'text',
  ref_mismatch: 'copy',
  duplicate_ref: 'copy',
  near_duplicate: 'copy',
  shared_cover_photo: 'image',
  possibly_outdated: 'clock',
  ai_rent_period: 'clock',
  size_format: 'ruler',
  area_vs_text: 'ruler',
  vague_location: 'pin',
  location_vs_title: 'pin',
  language_mismatch: 'globe',
  fact_conflict: 'alert',
  text_wording: 'text',
  counts_vs_text: 'home',
  details_contradict: 'alert',
  ai_mismatch: 'alert',
}

/** The icon for a group of findings, by what the check looks at; a list icon for checks we have no picture for. */
export const checkIcon = (code: string): IconName => checkIcons[code] ?? 'list'
