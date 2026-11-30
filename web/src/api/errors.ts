import { ApiError } from './client'

/**
 * i18n key for a failed request: the API's errorCode when it sent one, otherwise a
 * generic message by status.
 */
export function errorMessageKey(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.errorCode) return `errors.${error.errorCode}`
    if (error.status === 0) return 'errors.network_error'
  }
  return 'errors.generic'
}

/** i18n keys for per-field validation codes, e.g. { phoneNumber: "validation.invalid_phone" }. */
export function fieldErrorKeys(error: unknown): Record<string, string> {
  if (!(error instanceof ApiError)) return {}
  const keys: Record<string, string> = {}
  for (const [field, codes] of Object.entries(error.fieldErrors)) {
    if (codes[0]) keys[field] = `validation.${codes[0]}`
  }
  return keys
}
