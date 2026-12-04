import type { Finding, FindingKind, FindingSeverity } from '@/api/listings'

/** The parts of vue-i18n these helpers use, so both useI18n() and i18n.global fit. */
export type Translate = (key: string, params?: Record<string, unknown>) => string
type T = Translate
type Te = (key: string) => boolean

/** Badge class per finding kind: confirmed is proven, likely is suspected, verify needs a person. */
export const kindBadge: Record<FindingKind, string> = {
  confirmed: 'badge-sea',
  likely: 'badge-amber',
  verify: '',
}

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
      return t(`findings.checks.${finding.checkCode}`, {
        ...p,
        field,
        current: finding.currentValue ?? '',
      })
    case 'price_outlier':
      return t(
        p.direction === 'high'
          ? 'findings.checks.price_outlier_high'
          : 'findings.checks.price_outlier_low',
        p,
      )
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
