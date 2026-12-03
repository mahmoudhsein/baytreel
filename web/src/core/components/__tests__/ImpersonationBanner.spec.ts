import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import type { Impersonation } from '@/api/auth'
import { useAuthStore } from '@/core/stores/auth'
import ImpersonationBanner from '../ImpersonationBanner.vue'
import AgencyContext from '../AgencyContext.vue'

const view = (id: string, agencyId: string, agencyName: string): Impersonation => ({
  id,
  agencyId,
  agencyName,
  reason: 'Agency asked about a flagged listing',
  startedAt: '2026-12-01T10:00:00Z',
  expiresAt: '2026-12-01T11:00:00Z',
})

function signInAdmin(views: Impersonation[]) {
  const auth = useAuthStore()
  auth.me = {
    id: 'u1',
    phoneNumber: '+96170000000',
    name: null,
    language: 'en',
    isPlatformAdmin: true,
    agencies: [],
    impersonations: views,
  }
  return auth
}

describe('support views', () => {
  let fetchMock: ReturnType<typeof vi.fn<typeof globalThis.fetch>>

  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
    fetchMock = vi.fn<typeof globalThis.fetch>(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    )
    vi.stubGlobal('fetch', fetchMock)
  })

  afterEach(() => vi.unstubAllGlobals())

  const mountBanner = () => mount(ImpersonationBanner, { global: { plugins: [i18n] } })

  it('shows nothing without a support view', () => {
    expect(mountBanner().find('[data-test=impersonation-banner]').exists()).toBe(false)
    expect(
      mount(AgencyContext, { global: { plugins: [i18n] } })
        .find('[data-test=support-label]')
        .exists(),
    ).toBe(false)
  })

  it('names the agency and ends its support view', async () => {
    const auth = signInAdmin([view('i1', 'a1', 'Pilot agency')])
    const wrapper = mountBanner()
    expect(wrapper.text()).toContain('Pilot agency, read only')
    expect(wrapper.find('[data-test=switch-impersonation]').exists()).toBe(false)

    await wrapper.find('[data-test=stop-impersonation]').trigger('click')
    await flushPromises()

    expect(fetchMock.mock.calls[0]![0]).toBe('/api/admin/impersonation/i1')
    expect(fetchMock.mock.calls[0]![1]?.method).toBe('DELETE')
    expect(auth.impersonation).toBeNull()
    expect(wrapper.find('[data-test=impersonation-banner]').exists()).toBe(false)
  })

  it('shows the support view at the top of the side menu, switches to another and ends one', async () => {
    const auth = signInAdmin([view('i1', 'a1', 'Pilot agency'), view('i2', 'a2', 'Cedar Homes')])
    // The last one opened is shown first.
    expect(auth.currentAgency).toMatchObject({ id: 'a2', readOnly: true })

    const card = mount(AgencyContext, { global: { plugins: [i18n] } })
    expect(card.find('[data-test=support-label]').text()).toContain('Support view · read only')
    expect(card.find('[data-test=agency]').text()).toContain('Cedar Homes')
    // Not a role: a support view isn't a membership.
    expect(card.text()).not.toContain('Viewer')
    expect(card.findAll('[data-test=support-views] li').map((li) => li.text())).toEqual([
      'Pilot agencyEnd',
    ])

    await card.find('[data-test=support-view-a1]').trigger('click')
    expect(auth.currentAgency?.id).toBe('a1')
    expect(localStorage.getItem('baytreel.agency')).toBe('a1')

    await card.find('[data-test=end-support-view-a1]').trigger('click')
    await flushPromises()
    expect(fetchMock.mock.calls[0]![0]).toBe('/api/admin/impersonation/i1')
    expect(auth.impersonations.map((v) => v.agencyId)).toEqual(['a2'])
    expect(auth.currentAgency?.id).toBe('a2')
    expect(card.find('[data-test=support-views]').exists()).toBe(false)
  })

  it('switches views from the banner on a phone', async () => {
    const auth = signInAdmin([view('i1', 'a1', 'Pilot agency'), view('i2', 'a2', 'Cedar Homes')])
    const wrapper = mountBanner()

    await wrapper.find('[data-test=switch-impersonation]').setValue('a1')

    expect(auth.currentAgency?.id).toBe('a1')
    expect(wrapper.text()).toContain('Pilot agency, read only')
  })

  it('opening an agency again replaces its view and shows it', () => {
    const auth = signInAdmin([view('i1', 'a1', 'Pilot agency'), view('i2', 'a2', 'Cedar Homes')])
    auth.selectAgency('a2')

    auth.addImpersonation(view('i3', 'a1', 'Pilot agency'))

    expect(auth.impersonations.map((v) => v.id)).toEqual(['i2', 'i3'])
    expect(auth.currentAgency?.id).toBe('a1')
  })
})
