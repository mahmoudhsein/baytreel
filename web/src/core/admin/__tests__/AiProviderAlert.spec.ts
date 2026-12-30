import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { i18n, setLocale } from '@/i18n'
import type { AiProviderAlert as ProviderAlert } from '@/api/admin'
import AiProviderAlert from '../AiProviderAlert.vue'

const failure: ProviderAlert = {
  provider: 'anthropic',
  errorCode: 'provider_billing',
  rejected: 3,
  lastRejectedAt: '2026-12-30T08:00:00Z',
  lastSuccessfulAt: null,
}
function response(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

describe('AI provider alert', () => {
  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    setLocale('en')
  })

  it('shows distinct billing and authentication alerts for the same provider', async () => {
    setLocale('en')
    const fetcher = vi.fn<typeof fetch>().mockResolvedValue(response([
      failure,
      { ...failure, errorCode: 'provider_authentication', rejected: 2 },
    ]))
    vi.stubGlobal('fetch', fetcher)
    const wrapper = mount(AiProviderAlert, { global: { plugins: [i18n] } })
    try {
      await flushPromises()
      const banners = wrapper.findAll('.banner')
      expect(banners).toHaveLength(2)
      expect(banners[0]!.text()).toContain('3 billing-related AI failures')
      expect(banners[1]!.text()).toContain('2 authentication-related AI failures')
      expect(banners[1]!.text()).toContain('expired, revoked or invalid')
      expect(banners[1]!.get('a').attributes('href')).toBe('https://platform.claude.com/keys/api-keys')
    } finally {
      wrapper.unmount()
    }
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
    const wrapper = mount(AiProviderAlert, { global: { plugins: [i18n] } })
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
      expect(wrapper.find('[data-test=ai-provider-alerts]').exists()).toBe(false)
    } finally {
      wrapper.unmount()
    }
    await vi.advanceTimersByTimeAsync(60_000)
    expect(fetcher).toHaveBeenCalledTimes(4)
  })
})
