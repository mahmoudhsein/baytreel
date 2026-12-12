import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import PropertyFinder from '../PropertyFinder.vue'

function respond(body: unknown, status = 200) {
  const fetchMock = vi.fn<typeof fetch>(() =>
    Promise.resolve(
      new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }),
    ),
  )
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

const match = {
  id: 'm1',
  ref: 'A1',
  title: 'Apartment in Achrafieh',
  dealType: 'sale',
  category: 'Apartment',
  location: 'Achrafieh, Beirut',
  priceAmount: 380000,
  priceCurrency: 'USD',
  pricePeriod: 'total',
  bedrooms: 3,
  photoUrl: null,
  listingUrl: 'https://agency.example/property/A1',
}

describe('Property finder', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('sends only what was filled in and shows the matches with a link', async () => {
    const fetchMock = respond({ matches: [match] })
    const wrapper = mount(PropertyFinder, { global: { plugins: [i18n] } })
    await wrapper.find('[data-test="find-deal"]').setValue('sale')
    await wrapper.find('[data-test="find-area"]').setValue('Achrafieh')
    await wrapper.find('[data-test="find-price"]').setValue('400000')
    await wrapper.find('[data-test="finder"]').trigger('submit')
    await flushPromises()
    expect(JSON.parse(String(fetchMock.mock.calls[0]?.[1]?.body))).toEqual({
      dealType: 'sale',
      area: 'Achrafieh',
      maxPrice: 400000,
    })
    const card = wrapper.find('[data-test="match-A1"]')
    expect(card.text()).toContain('Apartment in Achrafieh')
    expect(card.find('a').attributes('href')).toBe('https://agency.example/property/A1')
  })

  it('says so when nothing fits', async () => {
    respond({ matches: [] })
    const wrapper = mount(PropertyFinder, { global: { plugins: [i18n] } })
    await wrapper.find('[data-test="finder"]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test="find-empty"]').exists()).toBe(true)
  })
})
