import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { i18n } from '@/i18n'
import type { Finding, ListingDetail, ListingSummary } from '@/api/listings'
import ListingsView from '../ListingsView.vue'
import ListingView from '../ListingView.vue'
import { findingMessage } from '../findings'
import { useAgencyStore } from '@/core/stores/agency'
import { useAuthStore } from '@/core/stores/auth'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const summary = (id: string, extra: Partial<ListingSummary> = {}): ListingSummary => ({
  id,
  ref: 'CD143282',
  status: 'active',
  dealType: 'sale',
  category: 'apartment',
  title: 'Apartment for sale in Achrafieh',
  priceAmount: 250000,
  priceCurrency: 'USD',
  location: 'Achrafieh',
  lastSeenAt: '2026-12-02T02:00:00Z',
  openFindings: 0,
  ...extra,
})

const finding = (extra: Partial<Finding>): Finding => ({
  id: 'f1',
  listingId: 'l1',
  listingRef: 'CD143282',
  listingTitle: null,
  checkCode: 'missing_field',
  checkVersion: 1,
  kind: 'confirmed',
  severity: 'missing',
  source: 'rule',
  field: 'attributes.bedrooms',
  currentValue: null,
  suggestedValue: null,
  params: {},
  confidence: null,
  status: 'open',
  createdAt: '2026-12-02T02:00:00Z',
  ...extra,
})

const page = { template: '<p>page</p>' }

function makeRouter(): Router {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/listings', name: 'listings', component: ListingsView },
      { path: '/listings/:id', name: 'listing', component: ListingView },
      { path: '/', name: 'home', component: page },
    ],
  })
}

describe('listings', () => {
  let fetchMock: ReturnType<typeof vi.fn<typeof fetch>>

  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    fetchMock = vi.fn<typeof fetch>()
    vi.stubGlobal('fetch', fetchMock)
  })

  afterEach(() => vi.unstubAllGlobals())

  async function mountAt(path: string, component: object) {
    const router = makeRouter()
    await router.push(path)
    const wrapper = mount(component, { global: { plugins: [i18n, router] } })
    await flushPromises()
    return { wrapper, router }
  }

  it('lists listings with their open findings and pages through them', async () => {
    fetchMock.mockResolvedValueOnce(
      json({ items: [summary('l1', { openFindings: 3 })], total: 120, page: 1, pageSize: 50 }),
    )
    const { wrapper, router } = await mountAt('/listings', ListingsView)

    expect(fetchMock.mock.calls[0]![0]).toBe('/api/listings?page=1')
    expect(wrapper.find('[data-test=listing-l1]').text()).toContain('CD143282')
    expect(wrapper.find('[data-test=finding-count]').text()).toBe('3 findings')
    // A cut-off title keeps its own direction, so an English one ends with … on its right in Arabic too.
    expect(wrapper.find('[data-test=title]').attributes('dir')).toBe('auto')
    expect(wrapper.find('[data-test=range]').text()).toBe('Showing 1–50 of 120')

    fetchMock.mockResolvedValueOnce(
      json({ items: [summary('l2')], total: 120, page: 2, pageSize: 50 }),
    )
    await wrapper.find('[data-test=next]').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query.page).toBe('2')
    expect(fetchMock.mock.calls[1]![0]).toBe('/api/listings?page=2')
  })

  it('shows the small check button and last check only to an agency that has Fix', async () => {
    fetchMock.mockImplementation(async (url) =>
      String(url).startsWith('/api/fix/ai-review')
        ? json({ latest: null })
        : json({ items: [], total: 0, page: 1, pageSize: 50 }),
    )
    const without = await mountAt('/listings', ListingsView)
    expect(without.wrapper.find('[data-test=run]').exists()).toBe(false)

    useAgencyStore().products = ['fix']
    useAuthStore().signIn({
      accessToken: 't',
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
      me: {
        id: 'u1',
        email: 'person@agency.com',
        name: 'Rana Khoury',
        language: 'en',
        isPlatformAdmin: false,
        agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' }],
      },
    })
    const { wrapper } = await mountAt('/listings', ListingsView)
    // The check button is a separate chunk, loaded when the page needs it.
    await vi.waitFor(() => expect(wrapper.find('[data-test=run]').exists()).toBe(true))
    await flushPromises()
    expect(wrapper.find('[data-test=run-start]').exists()).toBe(false)
    expect(wrapper.find('[data-test=run]').text()).toContain('No check yet.')
  })

  it('syncs only the sources the agency agreed to, shows progress and says when it fails', async () => {
    useAuthStore().signIn({
      accessToken: 't',
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
      me: {
        id: 'u1',
        email: 'person@agency.com',
        name: 'Rana Khoury',
        language: 'en',
        isPlatformAdmin: false,
        agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' }],
      },
    })
    const source = (id: string, extra: object = {}) => ({
      id,
      name: id,
      kind: 'website',
      enabled: true,
      permissionOnFile: true,
      syncing: false,
      ...extra,
    })
    const posts: string[] = []
    let sources = [
      source('s1'),
      source('s2', { permissionOnFile: false }),
      source('s3', { kind: 'file', fileUploadedAt: null }),
      source('s4', {
        kind: 'file',
        permissionOnFile: false,
        fileUploadedAt: '2026-12-01T00:00:00Z',
      }),
    ]
    let failWith: number | null = null
    fetchMock.mockImplementation(async (url, init) => {
      const path = String(url)
      if (init?.method === 'POST') {
        posts.push(path)
        if (failWith) return json({ status: failWith, errorCode: 'no_file' }, failWith)
        sources = sources.map((s) => (path.includes(s.id) ? { ...s, syncing: true } : s))
        return new Response(null, { status: 202 })
      }
      return path === '/api/sources'
        ? json(sources)
        : json({ items: [], total: 0, page: 1, pageSize: 50 })
    })
    const { wrapper } = await mountAt('/listings', ListingsView)

    const button = wrapper.find('[data-test=sync-start]')
    expect(button.text()).toBe('Sync')
    await button.trigger('click')
    await flushPromises()
    // A website with permission on file and a file that was uploaded; the others are left out. It shows as working.
    expect(posts).toEqual(['/api/sources/s1/sync', '/api/sources/s4/sync'])
    expect(wrapper.find('[data-test=sync-start]').text()).toBe('Syncing…')
    expect(wrapper.find('[data-test=sync-start]').attributes('disabled')).toBeDefined()

    // A failure is shown.
    sources = [source('s1')]
    failWith = 409
    const again = await mountAt('/listings', ListingsView)
    await again.wrapper.find('[data-test=sync-start]').trigger('click')
    await flushPromises()
    expect(again.wrapper.find('[data-test=sync-error]').exists()).toBe(true)
  })

  it('shows no sync button without an agreed source', async () => {
    useAuthStore().signIn({
      accessToken: 't',
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
      me: {
        id: 'u1',
        email: 'person@agency.com',
        name: 'Rana Khoury',
        language: 'en',
        isPlatformAdmin: false,
        agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' }],
      },
    })
    fetchMock.mockImplementation(async (url) =>
      String(url) === '/api/sources'
        ? json([{ id: 's2', name: 'x', kind: 'website', enabled: true, permissionOnFile: false }])
        : json({ items: [], total: 0, page: 1, pageSize: 50 }),
    )
    const { wrapper } = await mountAt('/listings', ListingsView)
    expect(wrapper.find('[data-test=sync]').exists()).toBe(false)
  })

  it('filters by chip and searches by REF, title or area from the first page', async () => {
    fetchMock.mockImplementation(async () => json({ items: [], total: 0, page: 1, pageSize: 50 }))
    const { wrapper } = await mountAt('/listings?page=3', ListingsView)

    await wrapper.find('[data-test=filter-findings]').trigger('click')
    await flushPromises()
    expect(fetchMock.mock.lastCall![0]).toBe('/api/listings?hasFindings=true&page=1')

    // "Changed in last sync" is a chip; "possibly removed" no longer is.
    expect(wrapper.find('[data-test=filter-possibly_removed]').exists()).toBe(false)
    await wrapper.find('[data-test=filter-changed]').trigger('click')
    await flushPromises()
    expect(fetchMock.mock.lastCall![0]).toBe('/api/listings?changedInLastSync=true&page=1')
    await wrapper.find('[data-test=filter-findings]').trigger('click')
    await flushPromises()

    vi.useFakeTimers()
    await wrapper.find('[data-test=search]').setValue(' rh199 ')
    const calls = fetchMock.mock.calls.length
    await vi.advanceTimersByTimeAsync(100)
    expect(fetchMock.mock.calls.length).toBe(calls)
    await vi.advanceTimersByTimeAsync(200)
    vi.useRealTimers()
    await flushPromises()
    expect(fetchMock.mock.lastCall![0]).toBe('/api/listings?hasFindings=true&q=rh199&page=1')
    expect(wrapper.find('[data-test=empty]').text()).toBe('No listings match.')
  })

  it('dims the old rows while another filter loads, never showing them as its answer', async () => {
    fetchMock.mockResolvedValueOnce(
      json({ items: [summary('l1')], total: 1, page: 1, pageSize: 50 }),
    )
    const { wrapper } = await mountAt('/listings', ListingsView)
    let answer: (r: Response) => void = () => {}
    fetchMock.mockImplementationOnce(() => new Promise<Response>((resolve) => (answer = resolve)))

    await wrapper.find('[data-test=filter-rent]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=filter-rent]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.find('[data-test=listings]').classes()).toContain('stale')

    answer(json({ items: [], total: 0, page: 1, pageSize: 50 }))
    await flushPromises()
    expect(wrapper.find('[data-test=empty]').text()).toBe('No listings match.')

    // Back to All: the empty "Rent" answer isn't shown as All's while it loads.
    let second: (r: Response) => void = () => {}
    fetchMock.mockImplementationOnce(() => new Promise<Response>((resolve) => (second = resolve)))
    await wrapper.find('[data-test=filter-all]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=empty]').exists()).toBe(false)
    expect(wrapper.find('[data-test=loading]').exists()).toBe(true)
    second(json({ items: [summary('l1')], total: 1, page: 1, pageSize: 50 }))
    await flushPromises()
    expect(wrapper.find('[data-test=listings]').classes()).not.toContain('stale')
  })

  it('shows every listing again when the search box is cleared', async () => {
    fetchMock.mockImplementation(async () => json({ items: [], total: 0, page: 1, pageSize: 50 }))
    const { wrapper, router } = await mountAt('/listings?ref=CS1071', ListingsView)
    expect((wrapper.find('[data-test=search]').element as HTMLInputElement).value).toBe('CS1071')

    await wrapper.find('[data-test=search-clear]').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query.ref).toBeUndefined()
    expect(fetchMock.mock.lastCall![0]).toBe('/api/listings?page=1')
    expect(wrapper.find('[data-test=search-clear]').exists()).toBe(false)
  })

  it('searches at once on Enter', async () => {
    fetchMock.mockImplementation(async () => json({ items: [], total: 0, page: 1, pageSize: 50 }))
    const { wrapper } = await mountAt('/listings', ListingsView)
    await wrapper.find('[data-test=search]').setValue('beit')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(fetchMock.mock.lastCall![0]).toBe('/api/listings?q=beit&page=1')
  })

  it('shows a listing with facts, findings and its page on the website', async () => {
    const detail: ListingDetail = {
      id: 'l1',
      vertical: 'real_estate',
      ref: 'RH19950',
      status: 'active',
      dealType: 'rent',
      category: 'apartment',
      title: 'Sea view apartment',
      description: 'Three bedrooms, parking.',
      priceAmount: 1450,
      priceCurrency: 'USD',
      pricePeriod: 'monthly',
      location: 'Mar Mikhael',
      attributes: {
        property_type: 'apartment',
        bedrooms: 3,
        size_sqm: 180,
        furnished: 'semi_furnished',
      },
      photoUrls: ['https://cdn.example/1.jpg'],
      sources: [
        {
          sourceId: 's1',
          sourceName: 'Website',
          kind: 'website',
          url: 'https://agency.example/p/1',
          lastSeenAt: '2026-12-02T02:00:00Z',
        },
      ],
      firstSeenAt: '2026-10-30T02:00:00Z',
      lastSeenAt: '2026-12-02T02:00:00Z',
      updatedAt: '2026-11-28T02:00:00Z',
    }
    fetchMock
      .mockResolvedValueOnce(json(detail))
      .mockResolvedValueOnce(json([finding({ field: 'attributes.bathrooms' })]))
    const { wrapper } = await mountAt('/listings/l1', ListingView)

    expect(fetchMock.mock.calls.map((c) => c[0])).toEqual([
      '/api/listings/l1',
      '/api/listings/l1/findings',
    ])
    expect(wrapper.find('[data-test=price]').text()).toBe('$1,450 / month')
    const facts = wrapper.find('[data-test=facts]').text()
    expect(facts).toContain('Apartment')
    expect(facts).toContain('180 m²')
    expect(facts).toContain('Semi furnished')
    expect(facts).toContain('BathroomsEmpty')
    expect(wrapper.find('[data-test=findings]').text()).toContain('Bathrooms is empty.')
    // No history, sources, tags or hints: just the findings, and the page on the website.
    expect(wrapper.find('[data-test=history]').exists()).toBe(false)
    expect(wrapper.find('[data-test=sources]').exists()).toBe(false)
    expect(wrapper.find('[data-test=findings]').text()).not.toMatch(/Missing|Polish|Fix|Check/)
    expect(wrapper.find('[data-test=view-on-site]').attributes('href')).toBe(
      'https://agency.example/p/1',
    )
  })

  it('says another agency’s listing is not found', async () => {
    fetchMock.mockImplementation(async () => json({ status: 404, errorCode: 'not_found' }, 404))
    const { wrapper } = await mountAt('/listings/l9', ListingView)

    expect(wrapper.find('[role=alert]').exists()).toBe(true)
  })

  it('words each check from its params', () => {
    const { t, te } = i18n.global
    expect(
      findingMessage(
        finding({
          checkCode: 'deal_type_price',
          currentValue: 'rent',
          params: { price: '450,000', threshold: '20,000' },
        }),
        t,
        te,
      ),
    ).toBe('Marked for rent at $450,000, above the $20,000 rent maximum. It may be a sale.')
    expect(
      findingMessage(
        finding({ checkCode: 'title_format', params: { problems: 'all_caps,ref_in_title' } }),
        t,
        te,
      ),
    ).toBe('The title needs work: in capitals, has the REF in it.')
    expect(
      findingMessage(
        finding({
          checkCode: 'ai_rent_period',
          kind: 'verify',
          params: { quote: 'Rent Price : 30,000$' },
        }),
        t,
        te,
      ),
    ).toBe(
      'The text gives the rent as “Rent Price : 30,000$” without saying per month or per year. State the period; the price stays as it is.',
    )
    expect(findingMessage(finding({ checkCode: 'new_check', field: 'title' }), t, te)).toBe(
      'Check Title.',
    )
    expect(
      findingMessage(
        finding({
          checkCode: 'ai_mismatch',
          field: 'attributes.bedrooms',
          currentValue: '2',
          params: { quote: '3 bedrooms' },
        }),
        t,
        te,
      ),
    ).toBe('Bedrooms says 2, but the text says “3 bedrooms”.')
  })
})
