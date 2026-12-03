import type { Translate } from './findings'

/**
 * "$250,000", "$1,200 / month"; prices are whole dollars, other currencies keep their code. Numbers
 * are written the same way in both languages (as in the product design), so show them left to right.
 */
export function formatPrice(
  amount: number | null,
  currency: string | null,
  period: 'total' | 'monthly' | 'yearly' | null | undefined,
  locale: string,
  t: Translate,
): string {
  if (amount === null) return ''
  const code = currency || 'USD'
  let text: string
  try {
    text = new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency: code,
      maximumFractionDigits: 0,
    }).format(amount)
  } catch {
    text = `${new Intl.NumberFormat('en-US').format(amount)} ${code}`
  }
  return period === 'monthly' || period === 'yearly'
    ? t(`listings.per.${period}`, { price: text })
    : text
}
