import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterLinkStub, flushPromises, mount } from '@vue/test-utils'
import { i18n } from '@/i18n'
import LeadMatches from '../LeadMatches.vue'
import LeadReply from '../LeadReply.vue'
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
const mountReply = (search: LeadSearch) =>
  mount(LeadReply, {
    props: { leadId: 'lead-1', search, busy: false },
    global: { plugins: [i18n] },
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

  it('shows three matches and a see more button that reveals all of them', async () => {
    const wrapper = mountWith({
      state: 'done',
      error: null,
      wants: null,
      matches: [
        match,
        { ...match, id: 'm2', ref: 'A2' },
        { ...match, id: 'm3', ref: 'A3' },
        { ...match, id: 'm4', ref: 'A4' },
      ],
      draft: noDraft,
    })
    expect(wrapper.findAll('.match')).toHaveLength(3)
    await wrapper.find('[data-test="search-more"]').trigger('click')
    expect(wrapper.findAll('.match')).toHaveLength(4)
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

  it('lets staff edit the drafted reply, copy it, and records the copy', async () => {
    const fetchMock = vi.fn<typeof fetch>(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    )
    vi.stubGlobal('fetch', fetchMock)
    const writeText = vi.fn<(text: string) => Promise<void>>(() => Promise.resolve())
    vi.stubGlobal('navigator', { clipboard: { writeText } })
    const wrapper = mountReply({
      state: 'done',
      error: null,
      wants: null,
      matches: [match],
      draft: { text: 'We have A1 for $380,000.', error: null },
    })
    const box = wrapper.find('[data-test="reply-text"]')
    expect((box.element as HTMLTextAreaElement).value).toBe('We have A1 for $380,000.')
    await box.setValue('We have A1 for $380,000. Want to visit?')
    await wrapper.find('[data-test="reply-copy"]').trigger('click')
    await flushPromises()
    expect(writeText).toHaveBeenCalledWith('We have A1 for $380,000. Want to visit?')
    expect(String(fetchMock.mock.calls[0]?.[0])).toContain(
      '/api/assistant/leads/lead-1/draft-copied',
    )
  })

  it('says so when no reply could be drafted', () => {
    const wrapper = mountReply({
      state: 'done',
      error: null,
      wants: null,
      matches: [],
      draft: { text: null, error: 'check_failed' },
    })
    expect(wrapper.find('[data-test="reply-failed"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="reply-text"]').exists()).toBe(false)
  })
})
