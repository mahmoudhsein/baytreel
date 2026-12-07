import { formatUsd } from '@/core/format'

type T = (key: string) => string
type Te = (key: string) => boolean

/** A fix's value as people read it: prices in dollars, deal types in words, long text cut. */
export function fixValue(
  field: string | null,
  value: string | null,
  t: T,
  te: Te,
  locale: string,
): string {
  if (field === 'status' && value === 'removed') return t('fix.live.removed')
  if (value === null || value === '') return '–'
  if (field === 'price_amount' && /^\d+$/.test(value)) return formatUsd(Number(value), locale)
  if (field === 'deal_type' && te(`listings.deal.${value}`)) return t(`listings.deal.${value}`)
  return value.length > 160 ? `${value.slice(0, 160)}…` : value
}
