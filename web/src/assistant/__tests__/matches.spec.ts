import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterLinkStub, mount } from '@vue/test-utils'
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

const noDraft = { text: null, error: null }

const mountWith = (search: LeadSearch) =>
  mount(LeadMatches, {
    props: { search, busy: false },
    global: { plugins: [i18n], stubs: { RouterLink: RouterLinkStub } },
  })

describe('Lead matches', () => {
  beforeEach(() => {
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows what was understood and the matching listings with a link', () => {
    const wrapper = mountWith({
      state: 'done',
      error: null,
      wants: {
        dealType: 'sale',
        category: 'Apartment',
        area: 'Achrafieh',
        maxPrice: 400000,
        bedrooms: 3,
      },
      matches: [match],
      draft: noDraft,
    })
    const wants = wrapper.find('[data-test="search-wants"]').text()
    expect(wants).toContain('Apartment · Buy')
    expect(wants).toContain('Achrafieh')
    expect(wants).toContain('up to $400,000')
    const card = wrapper.find('[data-test="match-A1"]')
    expect(card.text()).toContain('Apartment in Achrafieh')
    expect(card.findComponent(RouterLinkStub).props('to')).toEqual({
      name: 'listing',
      params: { id: 'm1' },
    })
    expect(card.find('img').exists()).toBe(false)
    expect(wrapper.find('[data-test="search-more"]').exists()).toBe(false)
  })

  it('shows two matches and a see more button that reveals all of them', async () => {
    const wrapper = mountWith({
      state: 'done',
      error: null,
      wants: null,
      matches: [match, { ...match, id: 'm2', ref: 'A2' }, { ...match, id: 'm3', ref: 'A3' }],
      draft: noDraft,
    })
    expect(wrapper.findAll('.match')).toHaveLength(2)
    await wrapper.find('[data-test="search-more"]').trigger('click')
    expect(wrapper.findAll('.match')).toHaveLength(3)
    expect(wrapper.find('[data-test="search-more"]').exists()).toBe(false)
  })

  it('says so while searching, when nothing fits, and offers a retry when it failed', async () => {
    expect(
      mountWith({ state: 'searching', error: null, wants: null, matches: [], draft: noDraft })
        .find('[data-test="search-searching"]')
        .exists(),
    ).toBe(true)
    expect(
      mountWith({
        state: 'done',
        error: null,
        wants: { dealType: 'rent', category: null, area: 'Hamra', maxPrice: null, bedrooms: null },
        matches: [],
        draft: noDraft,
      })
        .find('[data-test="search-none"]')
        .exists(),
    ).toBe(true)
    const failed = mountWith({
      state: 'failed',
      error: 'provider_error',
      wants: null,
      matches: [],
      draft: noDraft,
    })
    await failed.find('[data-test="search-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })

  it('shows nothing before the lead has said anything', () => {
    expect(
      mountWith({ state: 'none', error: null, wants: null, matches: [], draft: noDraft })
        .find('[data-test="lead-search"]')
        .exists(),
    ).toBe(false)
  })
})
