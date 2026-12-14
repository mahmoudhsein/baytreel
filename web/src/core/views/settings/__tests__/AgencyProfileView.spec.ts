import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import { configureAuth } from '@/api/client'
import type { Me, MemberRole } from '@/api/auth'
import { useAuthStore } from '@/core/stores/auth'
import AgencyProfileView from '../AgencyProfileView.vue'

function json(status: number, body: unknown = {}) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const profile = {
  displayNameEn: 'Demo Realty',
  displayNameAr: 'ديمو للعقارات',
  primaryColor: '#1d3b2f',
  website: 'https://demo.example',
  officePhones: ['+9611000000'],
  whatsAppNumber: '+96170000000',
  addressLine: 'Achrafieh',
  refPattern: null,
}

function me(role: MemberRole, extra: Partial<Me> = {}): Me {
  return {
    id: 'u1',
    email: 'person@agency.com',
    name: 'Rana Khoury',
    language: 'en',
    isPlatformAdmin: false,
    agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role }],
    ...extra,
  }
}

function signIn(user: Me) {
  const auth = useAuthStore()
  auth.signIn({
    accessToken: 't',
    expiresAt: new Date(Date.now() + 60_000).toISOString(),
    me: user,
  })
  configureAuth({
    getToken: () => auth.accessToken,
    getAgencyId: () => auth.currentAgency?.id ?? null,
    onUnauthorized: () => auth.signOut(),
  })
}

async function mountView() {
  const wrapper = mount(AgencyProfileView, { global: { plugins: [i18n] } })
  await flushPromises()
  return wrapper
}

describe('AgencyProfileView', () => {
  let fetchMock: ReturnType<typeof vi.fn<typeof fetch>>

  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    fetchMock = vi.fn<typeof fetch>()
    vi.stubGlobal('fetch', fetchMock)
  })

  afterEach(() => vi.unstubAllGlobals())

  it('loads the profile for the current agency', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, profile))

    const wrapper = await mountView()

    const [url, init] = fetchMock.mock.calls[0]!
    expect(url).toBe('/api/agency/profile')
    expect(new Headers(init!.headers).get('X-Agency-Id')).toBe('a1')
    expect((wrapper.find('#name-en').element as HTMLInputElement).value).toBe('Demo Realty')
    expect((wrapper.find('[data-test=color]').element as HTMLInputElement).value).toBe('#1d3b2f')
  })

  it('saves the edited profile, leaving out empty phones', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, profile))
    const wrapper = await mountView()

    await wrapper.find('[data-test=tab-contacts]').trigger('click')
    await wrapper.find('[data-test=add-phone]').trigger('click')
    await wrapper.find('[data-test=whatsapp]').setValue('+96171111111')
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, whatsAppNumber: '+96171111111' }))
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const [url, init] = fetchMock.mock.calls[1]!
    expect(url).toBe('/api/agency/profile')
    expect(init!.method).toBe('PUT')
    const body = JSON.parse(init!.body as string)
    expect(body.whatsAppNumber).toBe('+96171111111')
    expect(body.officePhones).toEqual(['+9611000000'])
    expect(wrapper.find('[data-test=saved]').exists()).toBe(true)
  })

  it('lists the agents with their phone in the Agents tab, and keeps the office phone', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, agents: [{ code: 'AB', name: 'Ali', phone: '+9613111222', optedOut: true }] }))
    const wrapper = await mountView()

    await wrapper.find('[data-test=tab-agents]').trigger('click')
    expect(wrapper.findAll('[data-test=agent-row]')).toHaveLength(1)
    await wrapper.find('[data-test=add-agent]').trigger('click')
    const inputs = wrapper.findAll('[data-test=agent-row]')[1]!.findAll('input')
    await inputs[0]!.setValue('CD')
    await inputs[2]!.setValue('03 555666')
    await wrapper.find('#alert-phone').setValue('01 234567')
    fetchMock.mockResolvedValueOnce(json(200, profile))
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const body = JSON.parse(fetchMock.mock.calls[1]![1]!.body as string)
    expect(body.agents).toEqual([
      { code: 'AB', name: 'Ali', phone: '+9613111222' },
      { code: 'CD', name: null, phone: '03 555666' },
    ])
    expect(body.alertPhone).toBe('01 234567')
  })

  it('tries the REF pattern on a sample REF, naming the agent part', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, profile))
    const wrapper = await mountView()

    await wrapper.find('[data-test=tab-rules]').trigger('click')
    await wrapper.find('#ref-pattern').setValue('^(?<agent>[A-Z]{2})\\d{4,6}$')
    await wrapper.find('[data-test=ref-sample]').setValue('RK12345')
    expect(wrapper.find('[data-test=ref-result]').text()).toBe('Matches. Agent: RK')
    await wrapper.find('[data-test=ref-sample]').setValue('12345')
    expect(wrapper.find('[data-test=ref-result]').text()).toBe("Doesn't match.")
    await wrapper.find('#ref-pattern').setValue('([A-Z')
    expect(wrapper.find('[data-test=ref-result]').text()).toBe('This is not a valid pattern.')
  })

  it('sets how old a listing is before it is checked, or turns the check off', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, outdatedAfterMonths: 6 }))
    const wrapper = await mountView()

    await wrapper.find('[data-test=tab-rules]').trigger('click')
    expect((wrapper.find('[data-test=outdated-months]').element as HTMLInputElement).value).toBe(
      '6',
    )
    await wrapper.find('[data-test=outdated-months]').setValue('12')
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, outdatedAfterMonths: 12 }))
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(JSON.parse(fetchMock.mock.calls[1]![1]!.body as string).outdatedAfterMonths).toBe(12)

    await wrapper.find('[data-test=outdated-check]').setValue(false)
    expect(wrapper.find('[data-test=outdated-months]').exists()).toBe(false)
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, outdatedAfterMonths: 0 }))
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    const puts = fetchMock.mock.calls.filter(([, init]) => init?.method === 'PUT')
    expect(JSON.parse(puts[1]![1]!.body as string).outdatedAfterMonths).toBe(0)
    expect((wrapper.find('[data-test=outdated-check]').element as HTMLInputElement).checked).toBe(
      false,
    )
  })

  it('opens the tab with the first field error', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, profile))
    const wrapper = await mountView()

    fetchMock.mockResolvedValueOnce(
      json(400, { status: 400, errors: { whatsAppNumber: ['invalid_phone'] } }),
    )
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=tab-contacts]').attributes('aria-selected')).toBe('true')
    expect(wrapper.find('[data-test=whatsapp-error]').text()).toBe('Enter a valid phone number.')
    expect(wrapper.find('[data-test=saved]').exists()).toBe(false)
  })

  it('keeps a support view read-only and sends the viewed agency', async () => {
    signIn(
      me('staff', {
        isPlatformAdmin: true,
        agencies: [],
        impersonations: [
          {
            id: 'i1',
            agencyId: 'a9',
            agencyName: 'Pilot agency',
            reason: 'Ticket 12',
            startedAt: '2026-12-02T10:00:00Z',
            expiresAt: '2026-12-02T11:00:00Z',
          },
        ],
      }),
    )
    fetchMock.mockResolvedValueOnce(json(200, profile))
    const wrapper = await mountView()

    expect(new Headers(fetchMock.mock.calls[0]![1]!.headers).get('X-Agency-Id')).toBe('a9')
    expect(wrapper.find('[data-test=save]').exists()).toBe(false)
    expect(wrapper.find('fieldset').attributes('disabled')).toBeDefined()
  })
})
