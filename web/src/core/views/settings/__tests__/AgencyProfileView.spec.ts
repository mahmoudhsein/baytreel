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

  it('saves the edited profile, without touching the office phones', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, profile))
    const wrapper = await mountView()

    await wrapper.find('[data-test=whatsapp]').setValue('+96171111111')
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, whatsAppNumber: '+96171111111' }))
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const [url, init] = fetchMock.mock.calls[1]!
    expect(url).toBe('/api/agency/profile')
    expect(init!.method).toBe('PUT')
    const body = JSON.parse(init!.body as string)
    expect(body.whatsAppNumber).toBe('+96171111111')
    expect(body).not.toHaveProperty('officePhones')
    expect(wrapper.find('[data-test=saved]').exists()).toBe(true)
  })

  it('lists the agents with their phone in the Agents tab', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(
      json(200, {
        ...profile,
        agents: [{ code: 'AB', name: 'Ali', phone: '+9613111222', optedOut: true }],
      }),
    )
    const wrapper = await mountView()

    await wrapper.find('[data-test=tab-recipients]').trigger('click')
    expect(wrapper.findAll('[data-test=agent-row]')).toHaveLength(1)
    await wrapper.find('[data-test=add-agent]').trigger('click')
    const inputs = wrapper.findAll('[data-test=agent-row]')[1]!.findAll('input')
    await inputs[0]!.setValue('CD')
    await inputs[2]!.setValue('03 555666')
    expect(wrapper.find('#alert-phone').exists()).toBe(false)
    fetchMock.mockResolvedValueOnce(json(200, profile))
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const body = JSON.parse(fetchMock.mock.calls[1]![1]!.body as string)
    expect(body.agents).toEqual([
      { code: 'AB', name: 'Ali', phone: '+9613111222' },
      { code: 'CD', name: null, phone: '03 555666' },
    ])
    expect(body).not.toHaveProperty('alertPhone')
  })

  it('splits the WhatsApp number into a country code and the rest, and sends them joined', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, profile))
    const wrapper = await mountView()
    expect((wrapper.find('[data-test=whatsapp-code]').element as HTMLSelectElement).value).toBe(
      '+961',
    )
    expect((wrapper.find('[data-test=whatsapp]').element as HTMLInputElement).value).toBe(
      '70000000',
    )

    await wrapper.find('[data-test=whatsapp-code]').setValue('+971')
    await wrapper.find('[data-test=whatsapp]').setValue('050 123 4567')
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, whatsAppNumber: '+971501234567' }))
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(JSON.parse(fetchMock.mock.calls[1]![1]!.body as string).whatsAppNumber).toBe(
      '+97150 123 4567',
    )
  })

  it('confirms a save with a snackbar that goes after a few seconds, on any tab', async () => {
    vi.useFakeTimers()
    try {
      signIn(me('staff'))
      fetchMock.mockResolvedValueOnce(json(200, profile))
      const wrapper = await mountView()
      await wrapper.find('#name-en').setValue('Changed')
      fetchMock.mockResolvedValueOnce(json(200, { ...profile, displayNameEn: 'Changed' }))
      await wrapper.find('form').trigger('submit')
      await flushPromises()
      await wrapper.find('[data-test=tab-recipients]').trigger('click')
      expect(wrapper.find('[data-test=saved]').exists()).toBe(true)
      expect(wrapper.find('[data-test=profile-form] [data-test=saved]').exists()).toBe(false)

      vi.advanceTimersByTime(3000)
      await flushPromises()
      expect(wrapper.find('[data-test=saved]').exists()).toBe(false)
    } finally {
      vi.useRealTimers()
    }
  })

  it('shows the colour in use as real text, even before one is chosen', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, primaryColor: null }))
    const wrapper = await mountView()
    expect((wrapper.find('[data-test=color]').element as HTMLInputElement).value).toBe('#0c4a6e')
    expect((wrapper.find('[data-test=save]').element as HTMLButtonElement).disabled).toBe(true)
  })

  it('offers Save and Cancel only for unsaved changes, and Cancel puts the saved values back', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, profile))
    const wrapper = await mountView()
    expect((wrapper.find('[data-test=save]').element as HTMLButtonElement).disabled).toBe(true)
    expect(wrapper.find('[data-test=unsaved]').text()).toBe('')

    await wrapper.find('#name-en').setValue('Changed')
    expect((wrapper.find('[data-test=save]').element as HTMLButtonElement).disabled).toBe(false)
    expect(wrapper.find('[data-test=unsaved]').text()).toBe('Unsaved changes')

    await wrapper.find('[data-test=cancel]').trigger('click')
    expect((wrapper.find('#name-en').element as HTMLInputElement).value).toBe('Demo Realty')
    expect((wrapper.find('[data-test=save]').element as HTMLButtonElement).disabled).toBe(true)
  })

  it('sets how old a listing is before it is checked, or turns the check off', async () => {
    signIn(me('staff'))
    fetchMock.mockResolvedValueOnce(json(200, { ...profile, outdatedAfterMonths: 6 }))
    const wrapper = await mountView()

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

    expect(wrapper.find('[data-test=tab-profile]').attributes('aria-selected')).toBe('true')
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
