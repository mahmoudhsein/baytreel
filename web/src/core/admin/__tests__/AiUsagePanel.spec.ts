import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { i18n, setLocale } from '@/i18n'
import type { AiCostRow, CostUsage } from '@/api/admin'
import AiUsagePanel from '../AiUsagePanel.vue'

function response(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const fix: AiCostRow = {
  agencyId: 'a1', agencyName: 'Pilot agency', product: 'fix', task: 'fix.check_listing',
  provider: 'anthropic', model: 'sonnet', batch: true, calls: 3, failed: 1, refused: 1,
  inputTokens: 2000, outputTokens: 500, cacheReadTokens: 100, cacheWriteTokens: 10, costUsd: 1.25,
}
const studio: AiCostRow = {
  ...fix, agencyId: 'a2', agencyName: 'Studio agency', product: 'studio', task: 'studio.write_post',
  calls: 1, failed: 0, refused: 0, costUsd: 0.75, batch: false,
}
function fixture(month: string): CostUsage {
  return {
    month,
    ai: [fix, studio],
    providers: [
      { provider: 'anthropic', amountUsd: null, updatedAt: null },
      { provider: 'zernio', amountUsd: null, updatedAt: null },
    ],
    signals: [{ key: 'zernio_accounts', quantity: 2 }],
  }
}

describe('admin cost usage', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    setLocale('en')
  })

  it('shows estimates, filters details and saves only entered actual costs without double counting', async () => {
    setLocale('en')
    const writes: unknown[] = []
    const fetcher = vi.fn<(url: string, init?: RequestInit) => Promise<Response>>(async (url, init) => {
      if (init?.method === 'PUT') {
        const body = JSON.parse(String(init.body))
        writes.push(body)
        return response({ provider: 'zernio', amountUsd: body.amountUsd, updatedAt: '2026-12-30T00:00:00Z' })
      }
      return response(fixture(new URL(url, 'https://test.invalid').searchParams.get('month')!))
    })
    vi.stubGlobal('fetch', fetcher)
    const wrapper = mount(AiUsagePanel, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.get('[data-test=estimated-ai]').text()).toBe('$2.00')
    expect(wrapper.get('[data-test=recorded-spend]').text()).toBe('–')
    expect(wrapper.get('[data-test=ai-usage]').text()).toContain('Pilot agency')
    await wrapper.get('[data-test=usage-product]').setValue('studio')
    expect(wrapper.get('[data-test=ai-detail]').text()).toContain('studio.write_post')
    expect(wrapper.get('[data-test=ai-detail]').text()).not.toContain('fix.check_listing')
    await wrapper.get('[data-test=usage-tab-providers]').trigger('click')
    const row = wrapper.get('[data-test=provider-zernio]')
    expect(row.text()).toContain('Not recorded')
    await row.get('[data-test=edit-zernio]').trigger('click')
    await row.get('[data-test=amount-zernio]').setValue('6')
    await row.get('form').trigger('submit')
    await flushPromises()
    expect(writes).toEqual([{ amountUsd: 6 }])
    expect(wrapper.get('[data-test=recorded-spend]').text()).toBe('$6.00')
    expect(wrapper.get('[data-test=estimated-ai]').text()).toBe('$2.00')
    await row.get('[data-test=edit-zernio]').trigger('click')
    await row.get('[data-test=amount-zernio]').setValue('0')
    await row.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[data-test=recorded-spend]').text()).toBe('$0.00')
    expect(row.text()).not.toContain('Not recorded')
    await wrapper.get('[data-test=usage-tab-signals]').trigger('click')
    expect(wrapper.get('[data-test=signal-zernio_accounts]').text()).toBe('2')
    wrapper.unmount()
  })

  it('loads the selected month and shows errors instead of stale totals', async () => {
    setLocale('en')
    const fetcher = vi.fn<(url: string) => Promise<Response>>(async (url) => {
      const month = new URL(url, 'https://test.invalid').searchParams.get('month')!
      return month === '2003-07' ? response({}, 500) : response(fixture(month))
    })
    vi.stubGlobal('fetch', fetcher)
    const wrapper = mount(AiUsagePanel, { global: { plugins: [i18n] } })
    await flushPromises()
    await wrapper.get('[data-test=usage-month]').setValue('2003-07')
    await flushPromises()
    expect(fetcher.mock.calls.some(([url]) => url.includes('month=2003-07'))).toBe(true)
    expect(wrapper.find('[data-test=estimated-ai]').exists()).toBe(false)
    expect(wrapper.find('[role=alert]').exists()).toBe(true)
    wrapper.unmount()
  })
})
