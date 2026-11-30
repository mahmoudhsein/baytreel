import { describe, expect, it } from 'vitest'
import { ApiError } from '../client'
import { errorMessageKey, fieldErrorKeys } from '../errors'

describe('errors', () => {
  it('maps the API error code to an i18n key', () => {
    expect(errorMessageKey(new ApiError(404, { errorCode: 'not_found' }))).toBe('errors.not_found')
  })

  it('maps network failures and unknown errors', () => {
    expect(errorMessageKey(new ApiError(0, {}))).toBe('errors.network_error')
    expect(errorMessageKey(new Error('boom'))).toBe('errors.generic')
  })

  it('maps the first validation code per field', () => {
    const error = new ApiError(400, { errors: { phone: ['invalid_phone', 'required'] } })
    expect(fieldErrorKeys(error)).toEqual({ phone: 'validation.invalid_phone' })
  })
})
