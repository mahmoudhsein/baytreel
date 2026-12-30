import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { i18n, setLocale } from '@/i18n'
import type { AiBillingAlert as BillingAlert } from '@/api/admin'
import AiBillingAlert from '../AiBillingAlert.vue'

const failure: BillingAlert = {
  provider: 'anthropic',
  rejected: 3,
  lastRejectedAt: '2026-12-30T08:00:00Z',
  lastSuccessfulAt: null,
}
function response(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

describe('AI billing alert', () => {
  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    setLocale('en')
  })

  it('refreshes automatically, keeps the previous alert on a read error and shows later success', async () => {
    vi.useFakeTimers()
    setLocale('en')
    const fetcher = vi.fn<typeof fetch>()
      .mockResolvedValueOnce(response([failure]))
      .mockResolvedValueOnce(response({}, 503))
      .mockResolvedValueOnce(response([{ ...failure, lastSuccessfulAt: '2026-12-30T08:05:00Z' }]))
      .mockResolvedValueOnce(response([]))
    vi.stubGlobal('fetch', fetcher)
    const wrapper = mount(AiBillingAlert, { global: { plugins: [i18n] } })
    try {
      await vi.advanceTimersByTimeAsync(0)
      await flushPromises()
      expect(wrapper.get('.banner').classes()).toContain('banner-bad')
      expect(wrapper.text()).toContain('3 billing-related AI failures')
      expect(wrapper.get('a').attributes('href')).toBe('https://platform.claude.com/spending/billing')

      await vi.advanceTimersByTimeAsync(60_000)
      expect(wrapper.get('.banner').classes()).toContain('banner-bad')
      await vi.advanceTimersByTimeAsync(60_000)
      expect(wrapper.get('.banner').classes()).not.toContain('banner-bad')
      expect(wrapper.text()).toContain('A later non-batch AI request succeeded')
      await vi.advanceTimersByTimeAsync(60_000)
      expect(wrapper.find('[data-test=ai-billing-alerts]').exists()).toBe(false)
    } finally {
      wrapper.unmount()
    }
    await vi.advanceTimersByTimeAsync(60_000)
    expect(fetcher).toHaveBeenCalledTimes(4)
  })
})
