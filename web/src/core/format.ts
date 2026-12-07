/** Date and time in the reader's language, in their own time zone. */
export function formatDateTime(iso: string | null | undefined, locale: string): string {
  if (!iso) return '–'
  return new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(
    new Date(iso),
  )
}

export function formatNumber(value: number, locale: string): string {
  return new Intl.NumberFormat(locale).format(value)
}

/** Dollars; `digits` fixes the decimals (0 for whole-dollar prices). */
export function formatUsd(value: number, locale: string, digits?: number): string {
  return new Intl.NumberFormat(locale, {
    style: 'currency',
    currency: 'USD',
    ...(digits === undefined
      ? {}
      : { minimumFractionDigits: digits, maximumFractionDigits: digits }),
  }).format(value)
}
