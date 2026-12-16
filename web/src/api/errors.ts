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

/** i18n keys for per-field validation codes, e.g. { email: "validation.invalid_email" }. */
export function fieldErrorKeys(error: unknown): Record<string, string> {
  if (!(error instanceof ApiError)) return {}
  const keys: Record<string, string> = {}
  for (const [field, codes] of Object.entries(error.fieldErrors)) {
    if (codes[0]) keys[field] = `validation.${codes[0]}`
  }
  return keys
}

/**
 * The one way a form shows a failed request: field errors go next to their fields, anything else
 * (and any field error the form has no place for, when `known` lists the fields it shows) becomes
 * the form-level message, so a failure is never silent.
 */
export function applyApiError(
  error: unknown,
  fieldErrors: { value: Record<string, string> },
  errorKey: { value: string | null },
  known?: readonly string[],
): void {
  const fields = fieldErrorKeys(error)
  fieldErrors.value = fields
  const names = Object.keys(fields)
  const unplaced = known ? names.some((n) => !known.includes(n)) : false
  errorKey.value = names.length === 0 ? errorMessageKey(error) : unplaced ? 'errors.validation_failed' : null
}
