import { beforeEach, describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { i18n } from '@/i18n'
import LeadMatches from '../LeadMatches.vue'
import type { LeadSearch } from '@/api/assistant'

const match = {
  id: 'm1',
  ref: 'A1',
  title: 'Apartment in Achrafieh',
  dealType: 'sale',
  category: 'Apartment',
  location: 'Achrafieh, Beirut',
  priceAmount: 380000,
  priceCurrency: 'USD',
  pricePeriod: 'total' as const,
  bedrooms: 3,
  photoUrl: null,
  listingUrl: 'https://agency.example/property/A1',
}

const mountWith = (search: LeadSearch) =>
  mount(LeadMatches, { props: { search, busy: false }, global: { plugins: [i18n] } })

describe('Lead matches', () => {
  beforeEach(() => {
    i18n.global.locale.value = 'en'
  })

  it('shows what was understood and the matching listings with a link', () => {
    const wrapper = mountWith({
      state: 'done',
      error: null,
      wants: { dealType: 'sale', category: 'Apartment', area: 'Achrafieh', maxPrice: 400000, bedrooms: 3 },
      matches: [match],
    })
    expect(wrapper.find('[data-test="search-wants"]').text()).toContain('Buy · Apartment · Achrafieh')
    const card = wrapper.find('[data-test="match-A1"]')
    expect(card.text()).toContain('Apartment in Achrafieh')
    expect(card.find('a').attributes('href')).toBe('https://agency.example/property/A1')
  })

  it('says so while searching, when nothing fits, and offers a retry when it failed', async () => {
    expect(mountWith({ state: 'searching', error: null, wants: null, matches: [] }).find('[data-test="search-searching"]').exists()).toBe(true)
    expect(
      mountWith({ state: 'done', error: null, wants: { dealType: 'rent', category: null, area: 'Hamra', maxPrice: null, bedrooms: null }, matches: [] })
        .find('[data-test="search-none"]').exists(),
    ).toBe(true)
    const failed = mountWith({ state: 'failed', error: 'provider_error', wants: null, matches: [] })
    await failed.find('[data-test="search-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })

  it('shows nothing before the lead has said anything', () => {
    expect(mountWith({ state: 'none', error: null, wants: null, matches: [] }).find('[data-test="lead-search"]').exists()).toBe(false)
  })
})
