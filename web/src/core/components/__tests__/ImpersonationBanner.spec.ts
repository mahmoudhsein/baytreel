import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import { useAuthStore } from '@/core/stores/auth'
import ImpersonationBanner from '../ImpersonationBanner.vue'

describe('ImpersonationBanner', () => {
  let fetchMock: ReturnType<typeof vi.fn<typeof globalThis.fetch>>

  beforeEach(() => {
    setActivePinia(createPinia())
    fetchMock = vi.fn<typeof globalThis.fetch>(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    )
    vi.stubGlobal('fetch', fetchMock)
  })

  afterEach(() => vi.unstubAllGlobals())

  it('shows nothing without a support view', () => {
    const wrapper = mount(ImpersonationBanner, { global: { plugins: [i18n] } })
    expect(wrapper.find('[data-test=impersonation-banner]').exists()).toBe(false)
  })

  it('names the agency and ends the support view', async () => {
    const auth = useAuthStore()
    auth.me = {
      id: 'u1',
      phoneNumber: '+96170000000',
      name: null,
      language: 'en',
      isPlatformAdmin: true,
      agencies: [],
      impersonation: {
        id: 'i1',
        agencyId: 'a1',
        agencyName: 'Pilot agency',
        reason: 'Agency asked about a flagged listing',
        startedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-01T11:00:00Z',
      },
    }
    const wrapper = mount(ImpersonationBanner, { global: { plugins: [i18n] } })
    expect(wrapper.text()).toContain('Support view of Pilot agency')

    await wrapper.find('[data-test=stop-impersonation]').trigger('click')
    await flushPromises()

    expect(fetchMock.mock.calls[0]![0]).toBe('/api/admin/impersonation')
    expect(fetchMock.mock.calls[0]![1]?.method).toBe('DELETE')
    expect(auth.impersonation).toBeNull()
    expect(wrapper.find('[data-test=impersonation-banner]').exists()).toBe(false)
  })
})
