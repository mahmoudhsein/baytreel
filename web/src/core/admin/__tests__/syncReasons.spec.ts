import { describe, expect, it } from 'vitest'
import { i18n } from '@/i18n'
import { syncReasonMessage, syncReasonText } from '../syncReasons'

const { t, te } = i18n.global
const text = (code: string) => syncReasonText(code, (k, p) => t(k, p), (k) => te(k, 'en'))

describe('sync reasons', () => {
  it('turns reason codes into sentences', () => {
    expect(text('fatal:reader_no_links')).toMatch(/no links/i)
    expect(text('test_limit:25')).toContain('25')
    expect(text('stopped')).not.toBe('stopped')
  })

  it('names what went wrong when the browser could not open the home page', () => {
    expect(syncReasonMessage('fatal:reader_render_timeout')).toEqual({
      key: 'admin.sources.reasons.fatal.reader_render',
      params: { detail: 'timeout' },
    })
    expect(text('fatal:reader_render_http_403')).toContain('http_403')
    expect(syncReasonMessage('fatal:reader_render_unavailable').key).toBe(
      'admin.sources.reasons.fatal.reader_render_unavailable',
    )
  })

  it('shows unknown codes as they are', () => {
    expect(text('fatal:something_new')).toBe('fatal:something_new')
    expect(text('whatever')).toBe('whatever')
  })
})
