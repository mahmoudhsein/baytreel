import { describe, expect, it } from 'vitest'
import { i18n } from '@/i18n'
import type { Finding } from '@/api/listings'
import { findingAction, findingMessage } from '../findings'

const t = i18n.global.t as (key: string, params?: Record<string, unknown>) => string
const te = i18n.global.te as (key: string) => boolean

const finding = (over: Partial<Finding>): Finding => ({
  id: 'f',
  listingId: 'l',
  listingRef: null,
  listingTitle: null,
  checkCode: 'x',
  checkVersion: 1,
  kind: 'confirmed',
  severity: 'serious',
  source: 'rule',
  field: null,
  currentValue: null,
  suggestedValue: null,
  params: {},
  confidence: null,
  status: 'open',
  createdAt: '',
  ...over,
})

describe('findings as staff see them', () => {
  it('has two actions: fix when there is a value to apply, check when a person must look', () => {
    expect(findingAction({ kind: 'confirmed', suggestedValue: '200 m²' })).toBe('fix')
    expect(findingAction({ kind: 'likely', suggestedValue: '3' })).toBe('fix')
    expect(findingAction({ kind: 'verify', suggestedValue: null })).toBe('check')
    expect(findingAction({ kind: 'likely', suggestedValue: null })).toBe('check')
  })

  it('says the same plain reason whichever check found it, without naming the check', () => {
    const area = findingMessage(
      finding({ checkCode: 'area_vs_text', params: { field: '232', text: '332' } }),
      t,
      te,
    )
    expect(area).toBe('The text says 332 m², but the size field says 232 m².')
    const counts = findingMessage(
      finding({
        checkCode: 'counts_vs_text',
        params: { what: 'bathrooms', field: '7', text: '9' },
      }),
      t,
      te,
    )
    expect(counts).toBe('The text says 9 bathrooms, but the field says 7.')
    const type = findingMessage(
      finding({ checkCode: 'type_vs_title', params: { title: 'house', type: 'apartment' } }),
      t,
      te,
    )
    expect(type).toMatch(/house/i)
    expect(`${area} ${counts} ${type}`).not.toMatch(/\bAI\b|\brule/i)
  })
})

describe('checkIcon', () => {
  it('picks an icon by what the check looks at, with a list icon for unknown checks', async () => {
    const { checkIcon } = await import('../findings')
    expect(checkIcon('deal_type_price')).toBe('swap')
    expect(checkIcon('price_outlier')).toBe('tag')
    expect(checkIcon('near_duplicate')).toBe('copy')
    expect(checkIcon('contact_in_text')).toBe('phone')
    expect(checkIcon('something_new')).toBe('list')
  })
})
