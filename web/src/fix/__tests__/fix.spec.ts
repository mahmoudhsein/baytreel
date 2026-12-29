import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { configureAuth } from '@/api/client'
import type { Me, MemberRole } from '@/api/auth'
import { useAuthStore } from '@/core/stores/auth'
import FixQueueView from '../FixQueueView.vue'
import FixOverviewView from '../FixOverviewView.vue'
import FixHistory from '../FixHistory.vue'
import RunCard from '../RunCard.vue'
import FixGroupView from '../FixGroupView.vue'
import FixReviewView from '../FixReviewView.vue'
import FixExportsView from '../FixExportsView.vue'
import FixDuplicatesView from '../FixDuplicatesView.vue'
import FindingCard from '../FindingCard.vue'
import { openDownload } from '@/core/download'
import type { Finding } from '@/api/listings'

vi.mock('@/core/download', () => ({ openDownload: vi.fn<(url: string) => void>() }))

function json(status: number, body: unknown = {}) {
  return new Response(status === 204 ? null : JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function signIn(role: MemberRole, extra: Partial<Me> = {}) {
  const auth = useAuthStore()
  auth.signIn({
    accessToken: 't',
    expiresAt: new Date(Date.now() + 60_000).toISOString(),
    me: {
      id: 'u1',
      email: 'person@agency.com',
      name: 'Rana Khoury',
      language: 'en',
      isPlatformAdmin: false,
      agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role }],
      ...extra,
    },
  })
  configureAuth({
    getToken: () => auth.accessToken,
    getAgencyId: () => auth.currentAgency?.id ?? null,
    onUnauthorized: () => auth.signOut(),
  })
}

const listing = {
  id: 'l1',
  vertical: 'real_estate',
  ref: 'RH19950',
  status: 'active',
  dealType: 'sale',
  category: 'apartment',
  title: 'APARTMENT/SALE/MAR MIKHAEL',
  description: null,
  priceAmount: 1450,
  priceCurrency: 'USD',
  pricePeriod: 'total',
  location: 'Mar Mikhael',
  attributes: { bedrooms: 2 },
  photoUrls: [],
  sources: [
    {
      sourceId: 's1',
      sourceName: 'Website',
      kind: 'website',
      url: 'https://agency.example/p/1',
      lastSeenAt: '2026-12-01T00:00:00Z',
    },
  ],
  firstSeenAt: '2026-11-01T00:00:00Z',
  lastSeenAt: '2026-12-01T00:00:00Z',
  updatedAt: '2026-12-01T00:00:00Z',
}

const titleFinding = {
  id: 'f1',
  listingId: 'l1',
  listingRef: 'RH19950',
  listingTitle: listing.title,
  checkCode: 'title_format',
  checkVersion: 1,
  kind: 'confirmed',
  severity: 'polish',
  source: 'rule',
  field: 'title',
  currentValue: listing.title,
  suggestedValue: 'Apartment for sale in Mar Mikhael',
  params: { problems: 'all_caps' },
  confidence: null,
  status: 'open',
  createdAt: '2026-12-01T00:00:00Z',
}

const outdatedFinding = {
  ...titleFinding,
  id: 'f2',
  checkCode: 'possibly_outdated',
  kind: 'verify',
  severity: 'serious',
  field: null,
  currentValue: null,
  suggestedValue: null,
  params: { days: '420' },
}

const proposal = (
  findingId: string,
  status: string,
  newValue: string | null,
  reason: string | null = null,
) => ({
  id: 'p-' + findingId,
  findingId,
  listingId: 'l1',
  field: findingId === 'f1' ? 'title' : null,
  oldValue: findingId === 'f1' ? listing.title : null,
  newValue,
  status,
  reason,
  decidedByUserId: 'u1',
  decidedByName: 'Rana Khoury',
  decidedAt: '2026-12-02T10:00:00Z',
  exported: false,
})

const emptyOverview = {
  totals: { listingsChecked: 0, listingsFine: 0, listingsWithIssues: 0, openChanges: 0 },
  progress: { handled: 0, total: 0, approved: 0, edited: 0, rejected: 0, exported: 0 },
  kinds: [
    { kind: 'confirmed', count: 0, groups: 0 },
    { kind: 'likely', count: 0, groups: 0 },
    { kind: 'verify', count: 0, groups: 0 },
  ],
  groups: [],
  verification: {
    exported: 0,
    live: 0,
    notLive: 0,
    cannotCheck: 0,
    notCheckedYet: 0,
    checkedAt: null,
  },
}

const spellingGroup = {
  checkCode: 'known_typo',
  kind: 'confirmed',
  severity: 'polish',
  count: 326,
  listings: 230,
  example: {
    findingId: 'f9',
    listingId: 'l1',
    listingRef: 'CD143282',
    listingTitle: 'Apartment in Batroun',
    photoUrl: null,
    field: 'description',
    currentValue: 'painthouse',
    suggestedValue: 'penthouse',
    params: { part: 'true', quote: 'painthouse' },
  },
  bulk: {
    mode: 'allowed',
    unlocked: true,
    count: 326,
    sampleDecided: 0,
    sampleApproved: 0,
    sampleNeeded: 0,
  },
}

const typoGroup = {
  ...spellingGroup,
  checkCode: 'ai_typo',
  kind: 'likely',
  count: 30,
  listings: 30,
  example: {
    ...spellingGroup.example,
    field: 'title',
    currentValue: 'Paint houses',
    suggestedValue: 'Penthouses',
  },
  bulk: {
    mode: 'never',
    unlocked: false,
    count: 0,
    sampleDecided: 0,
    sampleApproved: 0,
    sampleNeeded: 0,
  },
}

const vagueGroup = {
  ...spellingGroup,
  checkCode: 'vague_location',
  kind: 'verify',
  severity: 'missing',
  count: 16,
  listings: 16,
  example: {
    ...spellingGroup.example,
    field: 'location',
    currentValue: 'Other in Batroun',
    suggestedValue: null,
    params: { region: 'Batroun' },
  },
  bulk: {
    mode: 'never',
    unlocked: false,
    count: 0,
    sampleDecided: 0,
    sampleApproved: 0,
    sampleNeeded: 0,
  },
}

const overview = {
  totals: { listingsChecked: 1240, listingsFine: 860, listingsWithIssues: 380, openChanges: 372 },
  progress: { handled: 128, total: 500, approved: 100, edited: 8, rejected: 20, exported: 40 },
  kinds: [
    { kind: 'confirmed', count: 326, groups: 1 },
    { kind: 'likely', count: 30, groups: 1 },
    { kind: 'verify', count: 16, groups: 1 },
  ],
  groups: [spellingGroup, typoGroup, vagueGroup],
  verification: {
    exported: 0,
    live: 0,
    notLive: 0,
    cannotCheck: 0,
    notCheckedYet: 0,
    checkedAt: null,
  },
}

async function mountView(component: object, path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/fix/review', name: 'fix-queue', component: FixOverviewView },
      { path: '/fix/review/listings', name: 'fix-listings', component: FixQueueView },
      { path: '/fix/review/issues/:kind/:code', name: 'fix-group', component: FixGroupView },
      { path: '/fix/review/:id', name: 'fix-review', component: FixReviewView },
      { path: '/fix/exports', name: 'fix-exports', component: FixExportsView },
      { path: '/fix/duplicates', name: 'fix-duplicates', component: FixDuplicatesView },
      { path: '/fix/live', name: 'fix-live', component: { template: '<p />' } },
      { path: '/listings/:id', name: 'listing', component: { template: '<p />' } },
    ],
  })
  await router.push(path)
  const wrapper = mount(component, { global: { plugins: [i18n, router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('Fix review', () => {
  let calls: { key: string; body: unknown }[]
  let answers: Record<string, () => Response>

  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    calls = []
    answers = {}
    vi.stubGlobal(
      'fetch',
      vi.fn((url: string, init?: RequestInit) => {
        const key = `${init?.method ?? 'GET'} ${url}`
        calls.push({ key, body: init?.body ? JSON.parse(String(init.body)) : undefined })
        const answer = answers[key]
        return Promise.resolve(answer ? answer() : json(404, { errorCode: 'not_found' }))
      }),
    )
  })

  afterEach(() => vi.unstubAllGlobals())

  const last = () => calls[calls.length - 1]

  it('lists listings worst first and filters by what to do and by check', async () => {
    signIn('staff')
    answers['GET /api/findings/summary'] = () =>
      json(200, {
        counts: [
          { checkCode: 'title_format', kind: 'confirmed', severity: 'polish', count: 312 },
          { checkCode: 'possibly_outdated', kind: 'verify', severity: 'serious', count: 40 },
        ],
        listings: 320,
      })
    const page = {
      items: [
        {
          listingId: 'l1',
          ref: 'RH19950',
          title: listing.title,
          openFindings: 2,
          serious: 1,
          missing: 0,
          polish: 1,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 50,
    }
    answers['GET /api/fix/queue?page=1'] = () => json(200, page)
    answers['GET /api/fix/queue?action=fix&code=title_format&page=1'] = () =>
      json(200, { ...page, items: [], total: 0 })

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')

    expect(wrapper.find('[data-test=summary]').text()).toContain('320')
    const row = wrapper.find('[data-test=queue-l1]')
    expect(row.text()).toContain('RH19950')
    expect(row.text()).toContain('1 serious')
    expect(row.attributes('href')).toBe('/fix/review/l1')
    expect(wrapper.find('[data-test=action-fix]').text()).toBe('Fix')
    expect(wrapper.find('[data-test=action-check]').text()).toBe('Check')
    expect(wrapper.text()).not.toMatch(/\bAI\b|Likely|Confirmed|Verify/)

    await wrapper.find('[data-test=action-fix]').trigger('click')
    await wrapper.find('[data-test=check]').setValue('title_format')
    await flushPromises()

    expect(calls.map((c) => c.key)).toContain(
      'GET /api/fix/queue?action=fix&code=title_format&page=1',
    )
    expect(wrapper.find('[data-test=empty]').text()).toContain('No listings match')
  })

  it('bulk-approves one confirmed check for managers, sends the count seen, and undoes', async () => {
    signIn('staff')
    let open = 312
    answers['GET /api/findings/summary'] = () =>
      json(200, {
        counts: open
          ? [{ checkCode: 'title_format', kind: 'confirmed', severity: 'polish', count: open }]
          : [],
        listings: open ? 300 : 0,
      })
    const empty = { items: [], total: 0, page: 1, pageSize: 50 }
    answers['GET /api/fix/queue?page=1'] = () => json(200, empty)
    answers['GET /api/fix/queue?action=fix&page=1'] = () => json(200, empty)
    answers['GET /api/fix/queue?action=fix&code=title_format&page=1'] = () => json(200, empty)
    answers['POST /api/fix/bulk-approve'] = () => {
      open = 0
      return json(200, { batchId: 'b1', approved: 312 })
    }
    answers['DELETE /api/fix/bulk/b1'] = () => {
      open = 312
      return json(204)
    }

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    await wrapper.find('[data-test=action-fix]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=bulk]').exists()).toBe(false)

    await wrapper.find('[data-test=check]').setValue('title_format')
    await flushPromises()
    expect(wrapper.find('[data-test=bulk]').text()).toContain('312 eligible')

    await wrapper.find('[data-test=bulk-approve]').trigger('click')
    await wrapper.find('[data-test=bulk-confirm]').trigger('click')
    await flushPromises()

    const post = calls.find((c) => c.key === 'POST /api/fix/bulk-approve')
    expect(post?.body).toEqual({ code: 'title_format', expectedCount: 312, kind: 'confirmed' })
    expect(wrapper.find('[data-test=bulk-done]').text()).toContain('312 fixes approved')
    expect(wrapper.find('[data-test=bulk]').exists()).toBe(false)

    await wrapper.find('[data-test=bulk-undo]').trigger('click')
    await flushPromises()
    expect(calls.map((c) => c.key)).toContain('DELETE /api/fix/bulk/b1')
    expect(wrapper.find('[data-test=bulk-note]').text()).toContain('undone')
    expect(wrapper.find('[data-test=bulk]').exists()).toBe(true)
  })

  it('approves a suggestion, edits another value, undoes, and dismisses a verify finding', async () => {
    signIn('staff')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () =>
      json(200, [titleFinding, outdatedFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    answers['POST /api/fix/findings/f1/decision'] = () =>
      json(200, proposal('f1', 'approved', 'Apartment for sale in Mar Mikhael'))
    answers['DELETE /api/fix/findings/f1/decision'] = () => json(204)
    answers['POST /api/fix/findings/f2/decision'] = () =>
      json(200, proposal('f2', 'rejected', null, 'Owner confirmed'))

    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')

    expect(wrapper.find('[data-test=ref]').text()).toBe('RH19950')
    expect(wrapper.find('[data-test=open-count]').text()).toBe('2 left to decide')
    // The verify finding is serious, so it comes first; it has no suggestion and no Approve.
    const cards = wrapper.findAll('[data-test^=finding-]')
    expect(cards[0]!.attributes('data-test')).toBe('finding-f2')
    expect(cards[0]!.find('[data-test=approve]').exists()).toBe(false)

    const title = () => wrapper.find('[data-test=finding-f1]')
    await title().find('[data-test=approve]').trigger('click')
    await flushPromises()
    expect(last()).toEqual({
      key: 'POST /api/fix/findings/f1/decision',
      body: { action: 'approve' },
    })
    expect(title().find('[data-test=status]').text()).toBe('Approved')
    expect(title().find('[data-test=decided]').text()).toContain('Rana Khoury')

    await title().find('[data-test=undo]').trigger('click')
    await flushPromises()
    expect(title().find('[data-test=status]').exists()).toBe(false)

    answers['POST /api/fix/findings/f1/decision'] = () =>
      json(200, proposal('f1', 'edited', 'Sea-view apartment in Mar Mikhael'))
    await title().find('[data-test=edit]').trigger('click')
    expect((title().find('[data-test=edit-value]').element as HTMLTextAreaElement).value).toBe(
      'Apartment for sale in Mar Mikhael',
    )
    await title().find('[data-test=edit-value]').setValue('Sea-view apartment in Mar Mikhael')
    await title().find('[data-test=save-edit]').trigger('click')
    await flushPromises()
    expect(last()!.body).toEqual({
      action: 'edit',
      value: 'Sea-view apartment in Mar Mikhael',
    })
    expect(title().text()).toContain('Your edit')

    const outdated = () => wrapper.find('[data-test=finding-f2]')
    await outdated().find('[data-test=still-ok]').trigger('click')
    await flushPromises()
    expect(last()!.body).toEqual({ action: 'reject' })
    expect(outdated().find('[data-test=status]').text()).toBe('Dismissed')

    expect(wrapper.find('[data-test=all-done]').exists()).toBe(true)
    expect(wrapper.find('[data-test=open-count]').text()).toBe('Nothing left to decide')
  })

  it('edits a structured field with a dropdown or a number box, and shows prices with $', async () => {
    signIn('staff')
    const dealFinding = {
      ...titleFinding,
      id: 'f3',
      checkCode: 'deal_type_price',
      kind: 'likely',
      severity: 'serious',
      field: 'deal_type',
      currentValue: 'sale',
      suggestedValue: 'rent',
      params: { price: '1,450', threshold: '20,000' },
    }
    const priceFinding = {
      ...titleFinding,
      id: 'f4',
      checkCode: 'price_per_sqm',
      kind: 'likely',
      severity: 'serious',
      field: 'price_amount',
      currentValue: '1450',
      suggestedValue: '108000',
      params: {},
    }
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () =>
      json(200, [dealFinding, priceFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    answers['POST /api/fix/findings/f3/decision'] = () =>
      json(200, { ...proposal('f3', 'edited', 'sale'), field: 'deal_type' })
    answers['POST /api/fix/findings/f4/decision'] = () =>
      json(400, { status: 400, errors: { value: ['unsupported'] } })

    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    const deal = () => wrapper.find('[data-test=finding-f3]')
    expect(deal().text()).toContain('Rent')
    await deal().find('[data-test=edit]').trigger('click')
    const select = deal().find('[data-test=edit-value]')
    expect(select.element.tagName).toBe('SELECT')
    expect(select.findAll('option').map((o) => o.text())).toEqual(['Choose…', 'Sale', 'Rent'])
    expect((select.element as HTMLSelectElement).value).toBe('rent')
    await select.setValue('sale')
    await deal().find('[data-test=save-edit]').trigger('click')
    await flushPromises()
    expect(last()!.body).toEqual({ action: 'edit', value: 'sale' })

    const price = () => wrapper.find('[data-test=finding-f4]')
    expect(price().text()).toContain('$1,450')
    expect(price().text()).toContain('$108,000')
    await price().find('[data-test=edit]').trigger('click')
    const box = price().find('[data-test=edit-value]')
    expect(box.element.tagName).toBe('INPUT')
    expect(box.attributes('inputmode')).toBe('numeric')
    await box.setValue('45o000')
    await price().find('[data-test=save-edit]').trigger('click')
    await flushPromises()
    expect(price().find('.error-text').text()).toBe('Not supported.')
  })

  it('shows the listing without its field boxes, comments or a full-listing link, and links to the website', async () => {
    signIn('staff')
    answers['GET /api/listings/l1'] = () =>
      json(200, { ...listing, attributes: { bedrooms: 2, amenities: 'Pool, Gym' } })
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    expect(wrapper.find('[data-test=listing]').text()).not.toMatch(/amenities|Pool, Gym|Bedrooms/i)
    expect(wrapper.find('[data-test=listing]').text()).toContain('RH19950')
    expect(wrapper.text()).not.toMatch(/Full listing and history|Comments/i)
    const link = wrapper.find('[data-test=view-on-site]')
    expect(link.attributes('href')).toBe('https://agency.example/p/1')
    expect(link.attributes('target')).toBe('_blank')
  })

  it('says so when a listing has no website address to open', async () => {
    signIn('staff')
    answers['GET /api/listings/l1'] = () =>
      json(200, { ...listing, sources: [{ ...listing.sources[0], url: null }] })
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    expect(wrapper.find('[data-test=view-on-site]').exists()).toBe(false)
    expect(wrapper.find('[data-test=no-site-url]').text()).toContain('no website address')
  })

  it('asks for a check, with no suggested value, when there is nothing to apply', async () => {
    signIn('staff')
    const cover = {
      ...titleFinding,
      id: 'f5',
      checkCode: 'shared_cover_photo',
      kind: 'likely',
      field: null,
      currentValue: null,
      suggestedValue: null,
      params: { count: '5' },
    }
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [cover])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    // The explanation sits behind an info icon, not in the card; and there is no follow-up button.
    expect(
      wrapper.find('[data-test=finding-f5] [data-test=info]').attributes('aria-label'),
    ).toContain('Someone needs to look')
    expect(wrapper.find('[data-test=check-hint]').exists()).toBe(false)
    expect(wrapper.find('[data-test=follow-up]').exists()).toBe(false)
    expect(wrapper.find('[data-test=still-ok]').text()).toBe('OK')
    expect(wrapper.find('[data-test=tab-check]').exists()).toBe(false)
    expect(wrapper.text()).not.toMatch(/\bAI\b|\brule\b|Likely/i)
  })

  it('shows the API field error when an edit is empty', async () => {
    signIn('staff')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    answers['POST /api/fix/findings/f1/decision'] = () =>
      json(400, { status: 400, errors: { value: ['required'] } })
    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')

    await wrapper.find('[data-test=edit]').trigger('click')
    await wrapper.find('[data-test=edit-value]').setValue('')
    await wrapper.find('[data-test=save-edit]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=finding-f1] .error-text').exists()).toBe(true)
    expect(wrapper.find('[data-test=status]').exists()).toBe(false)
  })

  it('lets viewers read the review without deciding', async () => {
    signIn('viewer')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () =>
      json(200, [proposal('f1', 'approved', 'Apartment for sale in Mar Mikhael')])

    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')

    expect(wrapper.find('[data-test=read-only]').text()).toContain('only agents')
    expect(wrapper.find('[data-test=undo]').exists()).toBe(false)
    expect(wrapper.find('[data-test=approve]').exists()).toBe(false)
    expect(wrapper.find('[data-test=status]').text()).toBe('Approved')
  })

  it('shows the review beside the queue and moves down the list on next', async () => {
    signIn('staff')
    const item = (id: string) => ({
      listingId: id, ref: id, title: id, openFindings: 1, serious: 0, missing: 0, polish: 1,
    })
    let done = false
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, {
        items: done ? [item('l2'), item('l3')] : [item('l1'), item('l2'), item('l3')],
        total: 3, page: 1, pageSize: 50,
      })
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () =>
      json(200, [{ ...titleFinding, status: 'accepted' }])
    answers['GET /api/fix/listings/l1/proposals'] = () =>
      json(200, [proposal('f1', 'approved', 'x')])
    answers['GET /api/listings/l2'] = () => json(200, { ...listing, id: 'l2' })
    answers['GET /api/listings/l2/findings?status=all'] = () => json(200, [])
    answers['GET /api/fix/listings/l2/proposals'] = () => json(200, [])

    const { wrapper, router } = await mountView(FixQueueView, '/fix/review/l1')
    expect(wrapper.find('[data-test=queue-l1]').exists()).toBe(true)
    expect(wrapper.find('[data-test=listing]').exists()).toBe(true)

    done = true
    await wrapper.find('[data-test=next-listing]').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.fullPath).toBe('/fix/review/l2')
  })

  it('opens the next listing in the queue once everything is decided', async () => {
    signIn('staff')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () =>
      json(200, [{ ...titleFinding, status: 'accepted' }])
    answers['GET /api/fix/listings/l1/proposals'] = () =>
      json(200, [proposal('f1', 'approved', 'x')])
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, {
        items: [
          {
            listingId: 'l2',
            ref: 'X',
            title: 'x',
            openFindings: 1,
            serious: 0,
            missing: 0,
            polish: 1,
          },
        ],
        total: 1,
        page: 1,
        pageSize: 50,
      })
    answers['GET /api/listings/l2'] = () => json(200, { ...listing, id: 'l2' })
    answers['GET /api/listings/l2/findings?status=all'] = () => json(200, [])
    answers['GET /api/fix/listings/l2/proposals'] = () => json(200, [])

    const { wrapper, router } = await mountView(FixReviewView, '/fix/review/l1')
    await wrapper.find('[data-test=next-listing]').trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.fullPath).toBe('/fix/review/l2')
  })
  it('exports approved fixes, waits for the file, and downloads it', async () => {
    vi.useFakeTimers()
    try {
      signIn('staff')
      const pending = {
        id: 'e1',
        status: 'pending',
        language: 'ar',
        rows: 3,
        requestedByName: 'Rana Khoury',
        requestedAt: '2026-12-02T20:00:00Z',
        completedAt: null,
      }
      let overview: unknown = { waiting: 3, items: [] }
      answers['GET /api/fix/exports'] = () => json(200, overview)
      answers['GET /api/fix/exports/pending'] = () =>
        json(200, {
          total: 3,
          items: [
            {
              findingId: 'f9',
              listingId: 'l9',
              ref: 'CS1071',
              title: null,
              field: 'price_amount',
              oldValue: '1080',
              newValue: '108000',
              checkCode: 'price_per_sqm',
              status: 'edited',
              reason: null,
            },
            {
              findingId: 'f8',
              listingId: 'l8',
              ref: 'CS1085',
              title: null,
              field: null,
              oldValue: null,
              newValue: null,
              checkCode: 'shared_cover_photo',
              status: 'approved',
              reason: null,
            },
          ],
        })
      answers['POST /api/fix/exports'] = () => {
        overview = { waiting: 0, items: [pending] }
        return json(200, pending)
      }
      answers['GET /api/fix/exports/e1/download'] = () =>
        json(200, { url: 'https://files.example/e1.csv?X-Amz-Signature=x', fileName: 'f.csv' })

      const { wrapper } = await mountView(FixExportsView, '/fix/exports')
      expect(wrapper.find('[data-test=waiting]').text()).toContain('3')
      expect(wrapper.find('[data-test=none]').exists()).toBe(true)
      // What the export carries is listed before anyone presses Export, values as people read them.
      expect(wrapper.find('[data-test=pending-f9]').text()).toMatch(
        /CS1071\s*Price\s*\$1,080\s*\$108,000\s*Your edit/,
      )
      expect(wrapper.find('[data-test=pending-f8]').text()).toContain('Check and follow up')
      expect(wrapper.find('[data-test=pending]').text()).toContain('And 1 more.')

      await wrapper.find('[data-test=language]').setValue('ar')
      expect(wrapper.find('[data-test=create]').text()).toContain('Export 3 fixes')
      await wrapper.find('[data-test=create]').trigger('click')
      await flushPromises()

      expect(calls.find((c) => c.key === 'POST /api/fix/exports')?.body).toEqual({
        language: 'ar',
        format: 'xlsx',
        byAgent: false,
      })
      expect(wrapper.find('[data-test=export-e1] [data-test=status]').text()).toBe('Preparing')
      expect(wrapper.find('[data-test=create]').attributes('disabled')).toBeDefined()
      expect(wrapper.find('[data-test=download]').exists()).toBe(false)

      overview = { waiting: 0, items: [{ ...pending, status: 'ready' }] }
      await vi.advanceTimersByTimeAsync(3000)
      await flushPromises()
      expect(wrapper.find('[data-test=export-e1] [data-test=status]').text()).toBe('Ready')

      await wrapper.find('[data-test=download]').trigger('click')
      await flushPromises()
      expect(openDownload).toHaveBeenCalledWith('https://files.example/e1.csv?X-Amz-Signature=x')
      wrapper.unmount()
    } finally {
      vi.useRealTimers()
    }
  })

  it('preserves an export request error when refreshing the list', async () => {
    signIn('staff')
    answers['GET /api/fix/exports'] = () => json(200, { waiting: 1, items: [] })
    answers['GET /api/fix/exports/pending'] = () => json(200, { total: 1, items: [] })
    answers['POST /api/fix/exports'] = () => json(409, { errorCode: 'nothing_to_export' })

    const { wrapper } = await mountView(FixExportsView, '/fix/exports')
    await wrapper.find('[data-test=create]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[role=alert]').text()).toContain('No approved fix is waiting for an export.')
    expect(wrapper.find('[data-test=create]').attributes('disabled')).toBeUndefined()
    wrapper.unmount()
  })

  it('prevents exporting blind when the preview fails, and retries the preview', async () => {
    signIn('staff')
    answers['GET /api/fix/exports'] = () => json(200, { waiting: 1, items: [] })
    answers['GET /api/fix/exports/pending'] = () => json(500)
    const { wrapper } = await mountView(FixExportsView, '/fix/exports')

    expect(wrapper.find('[data-test=preview-error]').exists()).toBe(true)
    expect(wrapper.find('[data-test=create]').attributes('disabled')).toBeDefined()

    answers['GET /api/fix/exports/pending'] = () => json(200, { total: 1, items: [] })
    await wrapper.find('[data-test=retry-preview]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=preview-error]').exists()).toBe(false)
    expect(wrapper.find('[data-test=create]').attributes('disabled')).toBeUndefined()
    wrapper.unmount()
  })

  it('explains how to export again after file generation fails', async () => {
    signIn('staff')
    answers['GET /api/fix/exports'] = () =>
      json(200, {
        waiting: 1,
        items: [
          {
            id: 'failed',
            status: 'failed',
            language: 'en',
            format: 'xlsx',
            rows: 1,
            requestedAt: '2026-12-02T20:00:00Z',
            completedAt: '2026-12-02T20:01:00Z',
          },
        ],
      })
    answers['GET /api/fix/exports/pending'] = () => json(200, { total: 1, items: [] })
    const { wrapper } = await mountView(FixExportsView, '/fix/exports')
    expect(wrapper.find('[data-test=failed-hint]').text()).toContain('available to export again')
    expect(wrapper.find('[data-test=create]').attributes('disabled')).toBeUndefined()
    expect(wrapper.find('[data-test=download]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('exports a CSV split per agent and shows how many fixes are live', async () => {
    signIn('staff')
    answers['GET /api/fix/exports'] = () =>
      json(200, {
        waiting: 2,
        agentsInRefs: true,
        items: [
          {
            id: 'e2',
            status: 'ready',
            language: 'en',
            format: 'csv',
            byAgent: true,
            live: 4,
            rows: 6,
            requestedByName: 'Rana Khoury',
            requestedAt: '2026-12-02T20:00:00Z',
            completedAt: '2026-12-02T20:01:00Z',
          },
        ],
      })
    answers['GET /api/fix/exports/pending'] = () => json(200, { total: 2, items: [] })
    answers['POST /api/fix/exports'] = () => json(200, { id: 'e3', status: 'pending' })

    const { wrapper } = await mountView(FixExportsView, '/fix/exports')
    const row = wrapper.find('[data-test=export-e2]')
    expect(row.text()).toContain('one file per agent')
    expect(row.find('[data-test=live]').text()).toContain('4')
    expect(row.find('[data-test=download]').text()).toContain('ZIP')

    await wrapper.find('[data-test=format-csv]').trigger('click')
    await wrapper.find('[data-test=by-agent]').setValue(true)
    await wrapper.find('[data-test=create]').trigger('click')
    await flushPromises()
    expect(calls.find((c) => c.key === 'POST /api/fix/exports')?.body).toEqual({
      language: 'en',
      format: 'csv',
      byAgent: true,
    })
  })

  it('hides the per-agent option when REFs name no agent', async () => {
    signIn('staff')
    answers['GET /api/fix/exports'] = () => json(200, { waiting: 1, items: [] })
    answers['GET /api/fix/exports/pending'] = () => json(200, { total: 1, items: [] })
    const { wrapper } = await mountView(FixExportsView, '/fix/exports')
    expect(wrapper.find('[data-test=format-xlsx]').exists()).toBe(true)
    expect(wrapper.find('[data-test=by-agent]').exists()).toBe(false)
  })

  it('shows who else has the listing open on the review page', async () => {
    signIn('staff')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    answers['POST /api/fix/listings/l1/presence'] = () =>
      json(200, [{ userId: 'u2', name: 'Maya Haddad' }])

    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    expect(wrapper.find('[data-test=reviewing]').text()).toBe(
      'Maya Haddad has this listing open too',
    )
    // Nothing to assign: there is no reviewer picker.
    expect(wrapper.find('[data-test=assign-select]').exists()).toBe(false)
    expect(wrapper.find('[data-test=take]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('shows who is reviewing in the queue and has no assignment filter', async () => {
    signIn('staff')
    const item = {
      listingId: 'l1',
      ref: 'RH19950',
      title: listing.title,
      openFindings: 1,
      serious: 0,
      missing: 0,
      polish: 1,
    }
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, {
        items: [item, { ...item, listingId: 'l2' }],
        total: 2,
        page: 1,
        pageSize: 50,
        reviewing: [
          { userId: 'u2', name: 'Maya Haddad' },
          { userId: 'u3', name: 'Karim' },
        ],
      })

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    expect(wrapper.find('[data-test=assigned]').exists()).toBe(false)
    expect(wrapper.find('[data-test=assignee]').exists()).toBe(false)
    expect(wrapper.find('[data-test=reviewing]').text()).toBe(
      'Maya Haddad, Karim are reviewing too',
    )
  })

  it('shows exported decisions as final', async () => {
    signIn('staff')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () =>
      json(200, [{ ...proposal('f1', 'approved', titleFinding.suggestedValue), exported: true }])
    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    const card = wrapper.find('[data-test=finding-f1]')
    expect(card.find('[data-test=exported]').text()).toBe('Exported')
    expect(card.find('[data-test=undo]').exists()).toBe(false)
  })

  const dupListing = (id: string, ref: string, price: number, size: number) => ({
    id,
    findingId: 'f-' + id,
    ref,
    title: '3-bedroom apartment for sale in Achrafieh',
    description: null,
    priceAmount: price,
    priceCurrency: 'USD',
    pricePeriod: 'total',
    location: 'Achrafieh',
    category: 'apartment',
    attributes: { property_type: 'apartment', bedrooms: 3, size_sqm: size },
    photoUrls: [],
    link: `https://agency.example/p/${ref}`,
    firstSeenAt: '2026-11-01T00:00:00Z',
    lastSeenAt: '2026-12-01T00:00:00Z',
  })
  const group = {
    key: 'g1',
    reasons: ['facts'],
    status: 'open',
    keptListingId: null,
    exported: false,
    listings: [dupListing('d1', 'DP1001', 250000, 180), dupListing('d2', 'DP1002', 240000, 178)],
  }

  it('shows possible duplicates side by side, keeps one, and undoes', async () => {
    signIn('staff')
    answers['GET /api/fix/duplicates'] = () => json(200, [group])
    answers['POST /api/fix/duplicates/g1/decision'] = () =>
      json(200, { ...group, status: 'kept', keptListingId: 'd1' })
    answers['DELETE /api/fix/duplicates/g1/decision'] = () => json(204)

    const { wrapper } = await mountView(FixDuplicatesView, '/fix/duplicates')

    const tile = wrapper.find('[data-test=tile-d2]')
    expect(tile.text()).toContain('DP1002')
    expect(tile.text()).toContain('$240,000')
    expect(tile.text()).toContain('178 m²')
    expect(tile.find('.price').classes()).toContain('diff')
    expect(wrapper.find('[data-test=group-g1]').text()).toContain(
      'Similar price and size, same details',
    )

    await wrapper.find('[data-test=keep-d1]').trigger('click')
    expect(wrapper.find('[data-test=tile-d2] [data-test=tile-status]').text()).toBe('Take down')
    expect(wrapper.find('[data-test=reasons]').text()).toContain('Similar price and size')
    await wrapper.find('[data-test=save-next]').trigger('click')
    await flushPromises()
    expect(last()).toEqual({
      key: 'POST /api/fix/duplicates/g1/decision',
      body: { action: 'keep', keep: 'd1' },
    })
    expect(wrapper.find('[data-test=tile-d2] [data-test=tile-status]').text()).toBe('Take down')
    expect(wrapper.find('[data-test=decision]').text()).toContain('1 to take down')

    await wrapper.find('[data-test=undo]').trigger('click')
    await flushPromises()
    expect(last()!.key).toBe('DELETE /api/fix/duplicates/g1/decision')
    expect(wrapper.find('[data-test=keep-d1]').exists()).toBe(true)
  })

  it('can finish a partial exported group without reversing the exported removal', async () => {
    signIn('staff')
    const partial = { ...group, exported: true, allowedKeepIds: ['d1'] }
    answers['GET /api/fix/duplicates/g1'] = () => json(200, partial)
    answers['POST /api/fix/duplicates/g1/decision'] = () =>
      json(200, { ...partial, status: 'kept', keptListingId: 'd1', allowedKeepIds: null })
    const { wrapper } = await mountView(FixDuplicatesView, '/fix/duplicates?group=g1')

    expect(wrapper.text()).toContain('Complete the remaining review')
    expect(wrapper.find('[data-test=keep-d1]').exists()).toBe(true)
    expect(wrapper.find('[data-test=keep-d2]').exists()).toBe(false)
    expect(wrapper.find('[data-test=not-duplicates]').exists()).toBe(false)
    await wrapper.get('[data-test=keep-d1]').trigger('click')
    await wrapper.get('[data-test=save-next]').trigger('click')
    await flushPromises()
    expect(last()!.body).toEqual({ action: 'keep', keep: 'd1' })
    expect(wrapper.get('[data-test=decision]').text()).toContain('exported removals are unchanged')
    expect(wrapper.find('[data-test=undo]').exists()).toBe(false)
  })

  it('steps through groups one at a time and moves on after saving', async () => {
    signIn('staff')
    const g2 = {
      ...group,
      key: 'g2',
      listings: [dupListing('e1', 'EP1', 100, 50), dupListing('e2', 'EP2', 99, 50)],
    }
    answers['GET /api/fix/duplicates'] = () => json(200, [group, g2])
    answers['POST /api/fix/duplicates/g1/decision'] = () =>
      json(200, { ...group, status: 'kept', keptListingId: 'd1' })
    const { wrapper } = await mountView(FixDuplicatesView, '/fix/duplicates')

    expect(wrapper.find('[data-test=position]').text()).toBe('Group 1 of 2')
    expect(wrapper.find('[data-test=save-next]').attributes('disabled')).toBeDefined()
    await wrapper.find('[data-test=keep-d1]').trigger('click')
    await wrapper.find('[data-test=save-next]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=position]').text()).toBe('Group 2 of 2')
    expect(wrapper.find('[data-test=group-g2]').exists()).toBe(true)
  })

  it('marks a group as different properties, and viewers only compare', async () => {
    signIn('staff')
    answers['GET /api/fix/duplicates/g1'] = () => json(200, group)
    answers['POST /api/fix/duplicates/g1/decision'] = () =>
      json(200, { ...group, status: 'not_duplicates' })
    const { wrapper } = await mountView(FixDuplicatesView, '/fix/duplicates?group=g1')

    await wrapper.find('[data-test=not-duplicates]').trigger('click')
    await flushPromises()
    expect(last()!.body).toEqual({ action: 'not_duplicates' })
    expect(wrapper.find('[data-test=decision]').text()).toContain('different properties')

    setActivePinia(createPinia())
    signIn('viewer')
    const viewer = (await mountView(FixDuplicatesView, '/fix/duplicates?group=g1')).wrapper
    expect(viewer.find('[data-test=keep-d1]').exists()).toBe(false)
    expect(viewer.find('[data-test=not-duplicates]').exists()).toBe(false)
  })

  it('sends a near-duplicate finding to its group instead of approve or reject', async () => {
    signIn('staff')
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', component: { template: '<p />' } },
        { path: '/fix/duplicates', name: 'fix-duplicates', component: { template: '<p />' } },
      ],
    })
    await router.push('/')
    const finding = {
      ...outdatedFinding,
      checkCode: 'near_duplicate',
      kind: 'likely',
      params: { group: 'g1', count: '3', reasons: 'facts' },
    } as Finding
    const wrapper = mount(FindingCard, {
      props: { finding, proposal: null, canDecide: true },
      global: { plugins: [i18n, router] },
    })

    expect(wrapper.text()).toContain('Looks like the same property as 2 other listings.')
    expect(wrapper.find('[data-test=open-duplicates]').attributes('href')).toBe(
      '/fix/duplicates?group=g1',
    )
    expect(wrapper.find('[data-test=reject]').exists()).toBe(false)
  })

  it('starts one run that checks everything and shows how it goes', async () => {
    signIn('staff')
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, { items: [], total: 0, page: 1, pageSize: 50 })
    const done = {
      id: 'r1',
      status: 'done',
      limit: null,
      listings: 120,
      unchanged: 30,
      raised: 14,
      failed: 2,
      error: null,
      requestedByName: 'Rana Khoury',
      requestedAt: '2026-12-02T10:00:00Z',
      submittedAt: '2026-12-02T10:01:00Z',
      completedAt: '2026-12-02T11:00:00Z',
    }
    answers['GET /api/fix/overview'] = () => json(200, emptyOverview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])
    answers['GET /api/fix/ai-review'] = () => json(200, { latest: done })

    const { wrapper } = await mountView(RunCard, '/fix/overview')

    const card = wrapper.find('[data-test=run]')
    expect(card.find('[data-test=run-status]').text()).toContain(
      '120 listings read, 14 new findings',
    )
    // Short: the last check and one button, no long description or skipped line.
    expect(card.text()).not.toMatch(/skipped|no answer|One button/)
    // Nobody starts a check: no button, and no mention of the engines.
    expect(card.findAll('button')).toHaveLength(0)
    expect(card.text()).not.toMatch(/\bAI\b|\brules?\b/)
  })

  it('says why the last run stopped', async () => {
    signIn('staff')
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, { items: [], total: 0, page: 1, pageSize: 50 })
    answers['GET /api/fix/ai-review'] = () =>
      json(200, {
        latest: {
          id: 'r1',
          status: 'failed',
          limit: null,
          listings: 0,
          unchanged: 0,
          raised: 0,
          failed: 0,
          error: 'ai_budget_exceeded',
          requestedByName: null,
          requestedAt: '2026-12-02T10:00:00Z',
          submittedAt: null,
          completedAt: '2026-12-02T10:00:10Z',
        },
      })

    answers['GET /api/fix/overview'] = () => json(200, emptyOverview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])
    const { wrapper } = await mountView(RunCard, '/fix/overview')

    expect(wrapper.find('[data-test=run-status]').text()).toContain('limit is used up')
    expect(wrapper.find('[data-test=run-start]').exists()).toBe(false)
  })

  it('filters the queue by the agent named in REFs', async () => {
    signIn('staff')
    const item = {
      listingId: 'l1',
      ref: 'RH19950',
      title: listing.title,
      openFindings: 1,
      serious: 0,
      missing: 0,
      polish: 1,
      agent: 'RH',
    }
    const agents = [
      { agent: 'RH', listings: 3 },
      { agent: 'CD', listings: 1 },
      { agent: null, listings: 2 },
    ]
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, { items: [item], total: 6, page: 1, pageSize: 50, agents })
    answers['GET /api/fix/queue?agent=_none&page=1'] = () =>
      json(200, { items: [], total: 0, page: 1, pageSize: 50, agents })

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    const options = wrapper.findAll('[data-test=agent] option').map((o) => o.text())
    expect(options).toEqual(['All agents', 'RH (3)', 'CD (1)', 'No agent in REF (2)'])

    await wrapper.find('[data-test=agent]').setValue('_none')
    await flushPromises()
    expect(last()!.key).toBe('GET /api/fix/queue?agent=_none&page=1')
    // The choice stays available while the filtered page is empty.
    expect(wrapper.find('[data-test=agent]').exists()).toBe(true)
  })

  it('shows no agent filter when REFs name no agent', async () => {
    signIn('staff')
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, { items: [], total: 0, page: 1, pageSize: 50, agents: [] })
    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    expect(wrapper.find('[data-test=agent]').exists()).toBe(false)
  })

  it('opens Review with totals, progress and recent decisions and business categories', async () => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () => json(200, overview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])

    const { wrapper } = await mountView(FixOverviewView, '/fix/review')

    // One short line instead of four big totals and a legend.
    expect(wrapper.find('[data-test=progress]').text()).toBe(
      '372 changes to review · 128 of 500 done',
    )
    expect(wrapper.find('[data-test=history-empty]').exists()).toBe(true)
    expect(wrapper.find('[data-test=tabs]').exists()).toBe(false)
    expect(wrapper.find('[data-test=category-accuracy]').exists()).toBe(true)
  })

  it('opens the highest-impact business category first and shows every finding without confidence labels', async () => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () => json(200, overview)

    const { wrapper } = await mountView(FixOverviewView, '/fix/review')

    // Accuracy comes before content even though content has many more findings.
    expect(wrapper.find('[data-test=category-accuracy]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.find('[data-test=category-accuracy]').text()).toContain('16')
    expect(wrapper.find('[data-test=category-content]').text()).toContain('356')
    expect(wrapper.find('[data-test=tabs]').exists()).toBe(false)
    const vague = wrapper.find('[data-test=group-verify-vague_location]')
    expect(vague.text()).toContain('“Other in Batroun”')
    expect(vague.find('[data-test=affected-listings]').exists()).toBe(false)
    expect(wrapper.find('[data-test=group-confirmed-known_typo]').exists()).toBe(false)

    await wrapper.find('[data-test=category-content]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=tabs]').exists()).toBe(false)
    expect(wrapper.find('[data-test=category-content]').text()).toContain('356')
    expect(wrapper.text()).not.toMatch(/\bAI\b|\brules?\b|Serious/)

    const spelling = wrapper.find('[data-test=topic-spelling]')
    expect(spelling.find('[data-test=topic-count]').text()).toBe('356 findings')
    expect(spelling.find('[data-test=group-likely-ai_typo]').exists()).toBe(false)
    expect(spelling.find('[data-test=group-confirmed-known_typo]').exists()).toBe(false)
    const example = spelling.find('[data-test=topic-example]')
    expect(example.text()).toContain('CD143282')
    const change = example.get('[data-test=example-change]')
    expect(change.get('.before').text()).toContain('painthouse')
    expect(change.get('.after').text()).toContain('penthouse')
    const url = new URL(spelling.find('[data-test=review-topic-spelling]').attributes('href')!, 'https://example.test')
    expect(url.pathname).toBe('/fix/review/issues/topic/spelling')
    expect(url.searchParams.get('groups')).toBe('confirmed:known_typo,likely:ai_typo')
    expect(spelling.find('[data-test=skip-topic-spelling]').exists()).toBe(true)
    expect(spelling.findAll('a.btn-primary')).toHaveLength(1)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(true)
    expect(wrapper.text()).not.toMatch(/Sure fix|Likely fix|Needs checking/)
    await wrapper.find('[data-test=category-accuracy]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=tabs]').exists()).toBe(false)
    expect(wrapper.find('[data-test=group-verify-vague_location]').find('[data-test=group-confidence]').exists()).toBe(false)
  })

  it('retains the affected listing count when it differs from the finding count', async () => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () => json(200, {
      ...overview,
      groups: [{ ...vagueGroup, count: 16, listings: 15 }],
    })
    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=accuracy')
    const group = wrapper.get('[data-test=group-verify-vague_location]')
    expect(group.get('[data-test=affected-listings]').text()).toBe('in 15 listings')
  })

  it('consolidates room and field conflicts into one review action with an example and no confidence counts', async () => {
    signIn('staff')
    const rooms = {
      ...vagueGroup,
      checkCode: 'counts_vs_text',
      severity: 'serious',
      count: 20,
      listings: 20,
      example: { ...vagueGroup.example, field: 'attributes.bedrooms', currentValue: '4', suggestedValue: null,
        params: { text: '3', field: '4' } },
    }
    const fields = {
      ...typoGroup,
      checkCode: 'ai_mismatch',
      severity: 'serious',
      count: 15,
      listings: 12,
      // Both checks can concern the same listing. The topic total must count findings, not listings.
      example: { ...typoGroup.example, field: 'attributes.bedrooms', currentValue: '2', suggestedValue: '3' },
    }
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups: [rooms, fields, vagueGroup] })
    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=accuracy')

    const topic = () => wrapper.find('[data-test=topic-information_conflicts]')
    expect(topic().text()).toContain('Listing information conflicts')
    expect(topic().find('[data-test=topic-count]').text()).toBe('35 findings')
    expect(wrapper.findAll('[data-test=topic-information_conflicts]')).toHaveLength(1)
    expect(topic().find('[data-test=topic-confidence]').exists()).toBe(false)
    expect(topic().find('[data-test=topic-example]').exists()).toBe(true)
    expect(topic().find('[data-test=group-verify-counts_vs_text]').exists()).toBe(false)
    expect(topic().find('[data-test=group-likely-ai_mismatch]').exists()).toBe(false)
    expect(topic().findAll('[data-test=review-topic-information_conflicts]')).toHaveLength(1)
    const href = topic().find('[data-test=review-topic-information_conflicts]').attributes('href')!
    const url = new URL(href, 'https://example.test')
    expect(url.pathname).toBe('/fix/review/issues/topic/information_conflicts')
    expect(url.searchParams.get('groups')).toBe('verify:counts_vs_text,likely:ai_mismatch')
    expect(url.searchParams.has('confidence')).toBe(false)
    expect(url.searchParams.get('category')).toBe('accuracy')
    expect(wrapper.find('[data-test=group-verify-vague_location]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(false)

    await topic().find('[data-test=skip-topic-information_conflicts]').trigger('click')
    await flushPromises()
    expect(topic().find('[data-test=topic-count]').text()).toBe('35 findings')
    expect(wrapper.find('[data-test=skip-topic-information_conflicts]').exists()).toBe(false)
    expect(wrapper.find('[data-test=restore-topic-information_conflicts]').exists()).toBe(true)
    await wrapper.find('[data-test=restore-topic-information_conflicts]').trigger('click')
    expect(topic().find('[data-test=topic-count]').text()).toBe('35 findings')
  })

  it('consolidates all missing details into one review target', async () => {
    signIn('staff')
    const missingGroups = [
      { ...typoGroup, checkCode: 'ai_missing_detail', count: 277 },
      { ...typoGroup, checkCode: 'detail_in_text', count: 114 },
    ]
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups: [...overview.groups, ...missingGroups] })

    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=completeness')
    expect(wrapper.find('[data-test=category-completeness]').text()).toContain('391')
    expect(wrapper.find('[data-test=category-completeness]').attributes('aria-pressed')).toBe('true')
    const topic = wrapper.find('[data-test=topic-missing_information]')
    expect(topic.text()).toContain('Missing property information')
    expect(topic.find('[data-test=topic-count]').text()).toBe('391 findings')
    expect(topic.find('[data-test=group-likely-ai_missing_detail]').exists()).toBe(false)
    expect(topic.find('[data-test=group-likely-detail_in_text]').exists()).toBe(false)
    const url = new URL(topic.find('[data-test=review-topic-missing_information]').attributes('href')!, 'https://example.test')
    expect(url.pathname).toBe('/fix/review/issues/topic/missing_information')
    expect(url.searchParams.get('groups')).toBe('likely:ai_missing_detail,likely:detail_in_text')
    expect(topic.findAll('a.btn-primary')).toHaveLength(1)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(false)
  })

  it.each([
    { category: 'accuracy', topic: 'pricing', first: 'price_outlier', second: 'price_vs_text' },
    { category: 'content', topic: 'writing_format', first: 'title_format', second: 'text_wording' },
    { category: 'media', topic: 'check-shared_cover_photo', first: 'shared_cover_photo', second: 'shared_cover_photo' },
  ])('shows one $topic card and total with all check/kind streams', async ({ category, topic, first, second }) => {
    signIn('staff')
    const groups = [
      { ...typoGroup, checkCode: first, count: 127 },
      { ...vagueGroup, severity: 'polish', checkCode: second, count: 30 },
    ]
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups })
    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=' + category)
    const card = wrapper.find('[data-test=topic-' + topic + ']')
    expect(card.find('[data-test=topic-count]').text()).toBe('157 findings')
    expect(card.findAll('a.btn-primary')).toHaveLength(1)
    expect(card.find('a.btn-primary').text()).toBe('Review one by one')
    expect(card.findAll('[data-test=topic-example]')).toHaveLength(1)
    expect(wrapper.find('[data-test=category-' + category + ']').text()).toContain('157')
    const url = new URL(card.find('[data-test=review-topic-' + topic + ']').attributes('href')!, 'https://example.test')
    expect(url.pathname).toBe('/fix/review/issues/topic/' + topic)
    expect(url.searchParams.get('groups')).toBe('likely:' + first + ',verify:' + second)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(false)
  })

  it('keeps incorrect references and availability independent from duplicates', async () => {
    signIn('staff')
    const groups = [
      { ...vagueGroup, checkCode: 'duplicate_ref', count: 2 },
      { ...typoGroup, checkCode: 'near_duplicate', count: 1 },
      { ...vagueGroup, checkCode: 'ref_mismatch', count: 3 },
      { ...vagueGroup, checkCode: 'possibly_outdated', count: 3 },
    ]
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups })
    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=integrity')
    expect(wrapper.find('[data-test=topic-duplicates]').find('[data-test=topic-count]').text()).toBe('3 findings')
    expect(wrapper.find('[data-test=group-verify-ref_mismatch]').find('a.btn-primary').text()).toBe('Review one by one')
    expect(wrapper.find('[data-test=group-verify-possibly_outdated]').find('a.btn-primary').text()).toBe('Review one by one')
    expect(wrapper.find('[data-test=category-integrity]').text()).toContain('9')
  })

  it('localizes the business categories in Arabic and ignores legacy confidence filters', async () => {
    signIn('staff')
    i18n.global.locale.value = 'ar'
    answers['GET /api/fix/overview'] = () => json(200, overview)
    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=content&confidence=sure')
    expect(wrapper.find('[data-test=category-content]').text()).toContain('جودة المحتوى')
    expect(wrapper.find('[data-test=tabs]').exists()).toBe(false)
    expect(wrapper.find('[data-test=group-confidence]').exists()).toBe(false)
    expect(wrapper.find('[data-test=topic-spelling]').exists()).toBe(true)
    expect(wrapper.find('[data-test=review-topic-spelling]').exists()).toBe(true)
    expect(wrapper.find('[data-test=group-confirmed-known_typo]').exists()).toBe(false)
    expect(wrapper.find('[data-test=group-likely-ai_typo]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('تصحيح مؤكّد')
    expect(wrapper.find('[data-test=topic-spelling]').text()).toContain('الأخطاء الإملائية والمطبعية')
  })

  it('skips a group for now and puts it back', async () => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () => json(200, overview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])
    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=content')

    await wrapper.find('[data-test=skip-topic-spelling]').trigger('click')
    expect(wrapper.find('[data-test=restore-topic-spelling]').exists()).toBe(true)
    expect(wrapper.text()).toContain('Skipped for now: 1 group')
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(false)
    await wrapper.find('[data-test=restore-topic-spelling]').trigger('click')
    expect(wrapper.find('[data-test=skip-topic-spelling]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(true)
  })

  it('keeps the whole topic skipped if new check/kind streams arrive during refresh', async () => {
    signIn('staff')
    let groups = [spellingGroup]
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups })
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])
    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=content')
    await wrapper.find('[data-test=skip-topic-spelling]').trigger('click')
    groups = [spellingGroup, typoGroup]
    wrapper.findComponent(FixHistory).vm.$emit('changed')
    await flushPromises()
    expect(wrapper.findAll('[data-test=topic-spelling]')).toHaveLength(1)
    expect(wrapper.find('[data-test=topic-count]').text()).toBe('356 findings')
    expect(wrapper.find('[data-test=restore-topic-spelling]').exists()).toBe(true)
    expect(wrapper.find('[data-test=skip-topic-spelling]').exists()).toBe(false)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(false)
    await wrapper.find('[data-test=restore-topic-spelling]').trigger('click')
    expect(wrapper.find('[data-test=skip-topic-spelling]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(true)
  })

  it('offers one duplicate topic for shared REFs and possible duplicates, without bulk approval', async () => {
    signIn('staff')
    const dupes = {
      ...vagueGroup,
      checkCode: 'near_duplicate',
      kind: 'likely',
      example: { ...vagueGroup.example, field: null, currentValue: null },
    }
    const sameRef = { ...dupes, kind: 'verify', checkCode: 'duplicate_ref', count: 5, listings: 5 }
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups: [dupes, sameRef] })
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])
    const { wrapper } = await mountView(FixOverviewView, '/fix/review')
    // A likely finding with no suggested value still requires a decision, not bulk approval.
    expect(wrapper.find('[data-test=category-integrity]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.find('[data-test=group-confidence]').exists()).toBe(false)
    expect(wrapper.find('[data-test=category-integrity]').text()).toContain('21')
    const topic = wrapper.find('[data-test=topic-duplicates]')
    expect(topic.find('[data-test=topic-count]').text()).toBe('21 findings')
    const url = new URL(topic.find('[data-test=review-topic-duplicates]').attributes('href')!, 'https://example.test')
    expect(url.pathname).toBe('/fix/review/issues/topic/duplicates')
    expect(url.searchParams.get('groups')).toBe('likely:near_duplicate,verify:duplicate_ref')
    expect(topic.findAll('a.btn-primary')).toHaveLength(1)
    expect(topic.find('a.btn-primary').text()).toBe('Review one by one')
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(false)
  })

  it('approves all sure fixes at once, sending each count and kind, and undoes', async () => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () => json(200, overview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])
    answers['POST /api/fix/bulk-approve'] = () => json(200, { batchId: 'b1', approved: 326 })
    answers['DELETE /api/fix/bulk/b1'] = () => json(200, { batchId: 'b1', approved: 326 })

    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=content')
    await wrapper.find('[data-test=approve-all-sure]').trigger('click')
    expect(wrapper.find('[data-test=confirm]').text()).toContain('Approve 326 eligible corrections')
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()

    expect(calls.find((c) => c.key === 'POST /api/fix/bulk-approve')!.body).toEqual({
      code: 'known_typo',
      expectedCount: 326,
      kind: 'confirmed',
    })
    expect(wrapper.find('[data-test=bulk-done]').text()).toContain('326 approved')
    await wrapper.find('[data-test=bulk-undo]').trigger('click')
    await flushPromises()
    expect(calls.map((c) => c.key)).toContain('DELETE /api/fix/bulk/b1')
  })

  it('keeps an ineligible group one by one even without a confidence filter', async () => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups: overview.groups.filter((g) => g.kind === 'likely') })
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])

    const { wrapper } = await mountView(FixOverviewView, '/fix/review?category=content')
    expect(wrapper.find('[data-test=topic-spelling]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-all-sure]').exists()).toBe(false)
    expect(wrapper.find('[data-test=review-topic-spelling]').exists()).toBe(true)
  })

  it('shows the review history and undoes a decision from it', async () => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () => json(200, overview)
    answers['GET /api/fix/decisions?limit=15'] = () =>
      json(200, [
        {
          findingId: null,
          batchId: 'b1',
          listingId: null,
          listingRef: null,
          checkCode: 'size_format',
          status: 'approved',
          count: 326,
          newValue: null,
          decidedByName: 'Maya Saab',
          decidedAt: '2026-12-07T08:00:00Z',
          exported: false,
        },
        {
          findingId: 'f1',
          batchId: null,
          listingId: 'l1',
          listingRef: 'RH19950',
          checkCode: 'title_format',
          status: 'rejected',
          count: 1,
          newValue: null,
          decidedByName: 'Rana Khoury',
          decidedAt: '2026-12-07T07:00:00Z',
          exported: false,
        },
      ])
    answers['DELETE /api/fix/findings/f1/decision'] = () => json(204)

    const { wrapper } = await mountView(FixOverviewView, '/fix/review')

    const bulk = wrapper.find('[data-test=decision-b1]')
    expect(bulk.text()).toContain('Approved 326 at once')
    expect(bulk.text()).toContain('Maya Saab')
    expect(bulk.find('[data-test=undo-b1]').exists()).toBe(true)
    const single = wrapper.find('[data-test=decision-f1]')
    expect(single.text()).toContain('Kept as is')
    expect(single.text()).toContain('RH19950')
    await single.find('[data-test=undo-f1]').trigger('click')
    await flushPromises()
    expect(calls.map((c) => c.key)).toContain('DELETE /api/fix/findings/f1/decision')
  })

  it.each([
    { code: 'title_format', kind: 'confirmed', mode: 'allowed', visible: true },
    { code: 'ai_typo', kind: 'likely', mode: 'never', visible: false },
  ])('offers group bulk actions only when the server policy permits $code', async ({ code, kind, mode, visible }) => {
    signIn('staff')
    answers['GET /api/fix/overview'] = () =>
      json(200, {
        ...emptyOverview,
        groups: [{ ...spellingGroup, checkCode: code, kind, bulk: { ...spellingGroup.bulk, mode, unlocked: visible, count: visible ? 1 : 0 } }],
      })
    answers[`GET /api/findings?status=open&code=${code}&kind=${kind}&page=1&pageSize=100`] =
      () => json(200, {
        items: [{ ...titleFinding, checkCode: code, kind, source: code === 'ai_typo' ? 'ai' : 'rule' }],
        total: 1,
        page: 1,
        pageSize: 100,
      })
    answers['GET /api/listings/l1'] = () => json(200, listing)

    const { wrapper } = await mountView(FixGroupView, `/fix/review/issues/${kind}/${code}`)
    expect(wrapper.find('[data-test=finding-f1]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-remaining]').exists()).toBe(visible)
  })

  it('reviews both conflict checks in one queue with their original controls and no bulk approval', async () => {
    signIn('staff')
    const room = {
      ...outdatedFinding, id: 'room1', checkCode: 'counts_vs_text',
      field: 'attributes.bedrooms', currentValue: '4', params: { field: '4', text: '3', what: 'bedrooms' },
    }
    const field = {
      ...titleFinding, id: 'field1', checkCode: 'ai_mismatch', kind: 'likely', source: 'ai',
      field: 'attributes.bedrooms', currentValue: '2', suggestedValue: '3', params: { quote: '3 bedrooms' },
    }
    const groups = [
      { ...vagueGroup, checkCode: 'counts_vs_text', count: 1, example: { ...vagueGroup.example, suggestedValue: null } },
      { ...typoGroup, checkCode: 'ai_mismatch', count: 1, example: { ...typoGroup.example, suggestedValue: '3' } },
      { ...typoGroup, checkCode: 'area_vs_text', count: 1 },
    ]
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups })
    answers['GET /api/listings/l1'] = () => json(200, { ...listing, description: '3 bedrooms and a garden.' })
    answers['GET /api/findings?status=open&code=counts_vs_text&kind=verify&page=1&pageSize=100'] =
      () => json(200, { items: [room], total: 1, page: 1, pageSize: 100 })
    answers['GET /api/findings?status=open&code=ai_mismatch&kind=likely&page=1&pageSize=100'] =
      () => json(200, { items: [field], total: 1, page: 1, pageSize: 100 })

    const { wrapper } = await mountView(FixGroupView,
      '/fix/review/issues/topic/information_conflicts?category=accuracy&confidence=all&groups=verify:counts_vs_text,likely:ai_mismatch',
    )
    expect(wrapper.find('[data-test=position]').text()).toBe('Review finding 1 of 2')
    const header = wrapper.get('header.head')
    for (const control of ['previous', 'next', 'pause']) {
      expect(header.find(`[data-test=${control}]`).exists()).toBe(true)
      expect(wrapper.findAll(`[data-test=${control}]`)).toHaveLength(1)
    }
    expect(header.get('[data-test=previous]').attributes('disabled')).toBeDefined()
    const first = wrapper.find('[data-test=finding-room1]')
    expect(first.text()).not.toContain('Needs checking')
    expect(first.find('[data-test=still-ok]').exists()).toBe(true)
    expect(first.find('[data-test=approve]').exists()).toBe(false)
    const source = wrapper.get('[data-test=source-description]')
    expect(source.attributes('open')).toBeUndefined()
    expect(source.find('summary').text()).toBe('Description')
    expect(source.text()).toContain('3 bedrooms and a garden.')
    // Native details can be opened, but navigating to another finding (even of the same listing)
    // starts with the description collapsed again.
    const details = source.element as HTMLDetailsElement
    details.open = true
    expect(source.attributes('open')).toBeDefined()
    await wrapper.find('[data-test=next]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=source-description]').attributes('open')).toBeUndefined()
    const second = wrapper.find('[data-test=finding-field1]')
    expect(second.text()).not.toContain('Likely fix')
    expect(second.find('[data-test=approve]').exists()).toBe(true)
    expect(wrapper.find('[data-test=position]').text()).toBe('Review finding 2 of 2')
    expect(wrapper.find('[data-test=approve-remaining]').exists()).toBe(false)
    expect(wrapper.find('[data-test=pause]').attributes('href')).toBe('/fix/review?category=accuracy')
    expect(calls.some((call) => call.key.includes('code=area_vs_text'))).toBe(false)

    await wrapper.find('[data-test=previous]').trigger('click')
    expect(wrapper.find('[data-test=finding-room1]').exists()).toBe(true)
    expect(wrapper.find('[data-test=source-description]').attributes('open')).toBeUndefined()
  })

  it('reviews both cover-photo kinds in the same queue with safe individual actions', async () => {
    signIn('staff')
    const fix = { ...titleFinding, id: 'cover1', checkCode: 'shared_cover_photo', kind: 'likely',
      field: 'photos', currentValue: 'https://agency.example/banner.jpg', suggestedValue: 'https://agency.example/property.jpg', params: { count: '5', banner: 'true' } }
    const verify = { ...fix, id: 'cover2', kind: 'verify', suggestedValue: null }
    const groups = [
      { ...typoGroup, checkCode: 'shared_cover_photo', count: 1, example: { ...typoGroup.example, field: 'photos', suggestedValue: '2' } },
      { ...vagueGroup, checkCode: 'shared_cover_photo', count: 1, example: { ...vagueGroup.example, field: 'photos' } },
    ]
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups })
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/findings?status=open&code=shared_cover_photo&kind=likely&page=1&pageSize=100'] =
      () => json(200, { items: [fix], total: 1, page: 1, pageSize: 100 })
    answers['GET /api/findings?status=open&code=shared_cover_photo&kind=verify&page=1&pageSize=100'] =
      () => json(200, { items: [verify], total: 1, page: 1, pageSize: 100 })
    const { wrapper } = await mountView(FixGroupView,
      '/fix/review/issues/topic/check-shared_cover_photo?category=media&groups=likely:shared_cover_photo,verify:shared_cover_photo',
    )
    expect(wrapper.find('[data-test=position]').text()).toBe('Review finding 1 of 2')
    expect(wrapper.find('[data-test=finding-cover1]').find('[data-test=approve]').exists()).toBe(true)
    expect(wrapper.get('[data-test=current-cover] img').attributes('src')).toBe(fix.currentValue)
    expect(wrapper.get('[data-test=proposed-cover] img').attributes('src')).toBe(fix.suggestedValue)
    expect(wrapper.text()).not.toContain(fix.currentValue)
    expect(wrapper.text()).not.toContain(fix.suggestedValue)
    await wrapper.get('[data-test=proposed-cover] img').trigger('error')
    expect(wrapper.get('[data-test=proposed-cover]').text()).toContain('Photo unavailable')
    expect(wrapper.find('[data-test=edit]').exists()).toBe(false)
    expect(wrapper.find('[data-test=approve-remaining]').exists()).toBe(false)
    await wrapper.find('[data-test=next]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=finding-cover2]').find('[data-test=still-ok]').exists()).toBe(true)
    expect(wrapper.get('[data-test=current-cover] img').attributes('src')).toBe(verify.currentValue)
    expect(wrapper.find('[data-test=proposed-cover]').exists()).toBe(false)
    expect(wrapper.find('[data-test=approve]').exists()).toBe(false)
    expect(wrapper.find('[data-test=edit]').exists()).toBe(false)
    expect(wrapper.find('[data-test=position]').text()).toBe('Review finding 2 of 2')
    expect(wrapper.find('[data-test=pause]').attributes('href')).toBe('/fix/review?category=media')
  })

  it('shows shared REF and embeds one comparison per near-duplicate group; keeps exact API actions and undo', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    try {
      signIn('staff')
      const sameRef = { ...outdatedFinding, id: 'ref1', checkCode: 'duplicate_ref',
        params: { count: '2' }, field: 'ref', currentValue: 'RH19950' }
      const near = { ...outdatedFinding, id: 'f-d1', listingId: 'd1', checkCode: 'near_duplicate',
        kind: 'likely', params: { count: '2', group: 'g1', reasons: 'facts' } }
      const near2 = { ...near, listingId: 'd2', id: 'f-d2' }
      const groups = [
        { ...vagueGroup, checkCode: 'duplicate_ref', count: 1 },
        { ...typoGroup, checkCode: 'near_duplicate', count: 2 },
      ]
      let decided = false
      answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups })
      answers['GET /api/listings/l1'] = () => json(200, listing)
      answers['GET /api/findings?status=open&code=duplicate_ref&kind=verify&page=1&pageSize=100'] =
        () => json(200, { items: [sameRef], total: 1, page: 1, pageSize: 100 })
      answers['GET /api/findings?status=open&code=near_duplicate&kind=likely&page=1&pageSize=100'] =
        () => json(200, { items: decided ? [] : [near], total: decided ? 0 : 2, page: 1, pageSize: 1 })
      answers['GET /api/findings?status=open&code=near_duplicate&kind=likely&page=2&pageSize=100'] =
        () => json(200, { items: [near2], total: 2, page: 2, pageSize: 1 })
      answers['GET /api/fix/duplicates/g1'] = () => json(200, decided ? { ...group, status: 'kept', keptListingId: 'd1' } : group)
      answers['POST /api/fix/findings/ref1/decision'] = () => json(200, proposal('ref1', 'rejected', null))
      answers['POST /api/fix/duplicates/g1/decision'] = () => {
        decided = true
        return json(200, { ...group, status: 'kept', keptListingId: 'd1' })
      }
      answers['DELETE /api/fix/duplicates/g1/decision'] = () => {
        decided = false
        return json(204)
      }
      const { wrapper } = await mountView(FixGroupView,
        '/fix/review/issues/topic/duplicates?category=integrity&groups=verify:duplicate_ref,likely:near_duplicate',
      )
      expect(wrapper.find('[data-test=finding-ref1]').text()).toContain('2 listings share this REF')
      expect(wrapper.find('[data-test=still-ok]').exists()).toBe(true)
      expect(wrapper.find('[data-test=approve-remaining]').exists()).toBe(false)
      await wrapper.find('[data-test=still-ok]').trigger('click')
      await flushPromises()
      vi.advanceTimersByTime(600)
      await flushPromises()
      expect(wrapper.find('[data-test=tile-d1]').exists()).toBe(true)
      expect(wrapper.find('[data-test=tile-d2]').exists()).toBe(true)
      expect(wrapper.find('[data-test=position]').text()).toBe('Review item 2')
      expect(wrapper.find('[data-test=approve-remaining]').exists()).toBe(false)
      expect(wrapper.find('[data-test=approve]').exists()).toBe(false)
      // The second member is on another page, but must not create a second comparison.
      await wrapper.find('[data-test=next]').trigger('click')
      await flushPromises()
      expect(wrapper.find('[data-test=position]').text()).toBe('Review item 2')
      expect(calls.some((call) => call.key.includes('near_duplicate&kind=likely&page=2'))).toBe(true)
      expect(calls.filter((call) => call.key === 'GET /api/fix/duplicates/g1')).toHaveLength(1)
      await wrapper.find('[data-test=keep-d1]').trigger('click')
      await wrapper.find('[data-test=save-next]').trigger('click')
      await flushPromises()
      expect(calls.find((c) => c.key === 'POST /api/fix/duplicates/g1/decision')?.body).toEqual({ action: 'keep', keep: 'd1' })
      expect(wrapper.text()).toContain('0 remaining')
      expect(wrapper.find('[data-test=undo]').exists()).toBe(true)
      await wrapper.find('[data-test=undo]').trigger('click')
      await flushPromises()
      expect(calls.some((c) => c.key === 'DELETE /api/fix/duplicates/g1/decision')).toBe(true)
      expect(wrapper.text()).toContain('2 remaining')
      expect(wrapper.find('[data-test=save-next]').exists()).toBe(true)
      expect(calls.some((c) => c.key.startsWith('POST /api/fix/findings/f-d'))).toBe(false)
      wrapper.unmount()
    } finally {
      vi.useRealTimers()
    }
  })

  it('keeps after-sample bulk scoped to the exact check/kind and reloads ineligible findings after approval and undo', async () => {
    signIn('staff')
    let unlocked = false
    let applied = false
    const rule = { ...titleFinding, id: 'rule1', checkCode: 'known_typo', kind: 'likely', currentValue: 'painthouse', suggestedValue: 'penthouse' }
    const ineligible = { ...rule, id: 'rule2', suggestedValue: null }
    const ai = { ...titleFinding, id: 'ai1', checkCode: 'ai_typo', kind: 'likely', source: 'ai' }
    const groups = () => [
      { ...spellingGroup, kind: 'likely', count: applied ? 1 : 2,
        bulk: { ...spellingGroup.bulk, mode: 'after_sample', count: applied ? 0 : 1, unlocked } },
      { ...typoGroup, count: 1 },
    ]
    answers['GET /api/fix/overview'] = () => json(200, { ...overview, groups: groups() })
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/findings?status=open&code=known_typo&kind=likely&page=1&pageSize=100'] =
      () => json(200, { items: applied ? [ineligible] : [rule, ineligible], total: applied ? 1 : 2, page: 1, pageSize: 100 })
    answers['GET /api/findings?status=open&code=ai_typo&kind=likely&page=1&pageSize=100'] =
      () => json(200, { items: [ai], total: 1, page: 1, pageSize: 100 })
    answers['POST /api/fix/bulk-approve'] = () => {
      applied = true
      return json(200, { batchId: 'spell-batch', approved: 1 })
    }
    answers['DELETE /api/fix/bulk/spell-batch'] = () => {
      applied = false
      return json(204)
    }
    const { wrapper } = await mountView(FixGroupView,
      '/fix/review/issues/topic/spelling?category=content&groups=likely:known_typo,likely:ai_typo',
    )
    expect(wrapper.find('[data-test=finding-rule1]').exists()).toBe(true)
    await wrapper.find('[data-test=approve-remaining]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=confirm]').exists()).toBe(false)
    expect(wrapper.text()).toContain('decide a few more one by one')
    expect(calls.some((c) => c.key === 'POST /api/fix/bulk-approve')).toBe(false)
    unlocked = true
    await wrapper.find('[data-test=approve-remaining]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=confirm]').text()).toContain('Approve 1 eligible correction for')
    await wrapper.find('[data-test=next]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=finding-rule2]').exists()).toBe(true)
    expect(wrapper.find('[data-test=confirm]').exists()).toBe(false)
    await wrapper.find('[data-test=previous]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=confirm]').exists()).toBe(false)
    await wrapper.find('[data-test=approve-remaining]').trigger('click')
    await flushPromises()
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()
    expect(calls.find((c) => c.key === 'POST /api/fix/bulk-approve')?.body).toEqual({ code: 'known_typo', kind: 'likely', expectedCount: 1 })
    expect(wrapper.find('[data-test=topic-bulk-done]').text()).toContain('1 approved')
    expect(wrapper.find('[data-test=finding-rule2]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-remaining]').exists()).toBe(false)
    await wrapper.find('[data-test=next]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=finding-ai1]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-remaining]').exists()).toBe(false)
    await wrapper.find('[data-test=topic-bulk-undo]').trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.key === 'DELETE /api/fix/bulk/spell-batch')).toBe(true)
    expect(wrapper.find('[data-test=finding-rule1]').exists()).toBe(true)
  })

  it('reviews a group one finding at a time and moves on after a decision', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    signIn('staff')
    const contact = {
      ...titleFinding,
      id: 'c1',
      checkCode: 'known_typo',
      field: 'description',
      currentValue: 'paint house',
      suggestedValue: 'penthouse',
      params: { part: 'true', quote: 'paint house' },
    }
    answers[
      'GET /api/findings?status=open&code=known_typo&kind=confirmed&page=1&pageSize=100'
    ] = () =>
      json(200, {
        items: [contact, { ...contact, id: 'c2', listingId: 'l2', listingRef: 'RH2' }],
        total: 2,
        page: 1,
        pageSize: 100,
      })
    answers['GET /api/fix/overview'] = () => json(200, emptyOverview)
    answers['GET /api/listings/l1'] = () =>
      json(200, { ...listing, description: 'An apartment with a paint house above.' })
    answers['GET /api/listings/l2'] = () => json(200, { ...listing, id: 'l2', ref: 'RH2' })
    answers['POST /api/fix/findings/c1/decision'] = () =>
      json(200, { ...proposal('c1', 'approved', 'penthouse'), field: 'description' })

    const { wrapper } = await mountView(
      FixGroupView,
      '/fix/review/issues/confirmed/known_typo?category=content&confidence=sure',
    )

    expect(wrapper.find('[data-test=pause]').attributes('href')).toBe('/fix/review?category=content')
    expect(wrapper.find('[data-test=position]').text()).toBe('Review listing 1 of 2')
    const card = wrapper.find('[data-test=finding-c1]')
    expect(card.text()).toContain('Spelling mistake')
    expect(card.text()).toContain('In Description')
    expect(card.text()).toContain('penthouse')
    expect(wrapper.find('[data-test=listing]').text()).toContain('Mar Mikhael')
    const source = wrapper.find('[data-test=source-description]')
    expect(source.exists()).toBe(true)
    expect(source.find('summary').text()).toBe('Description')
    expect(source.text()).toContain('An apartment with a paint house above.')
    expect(source.attributes('open')).toBeUndefined()

    await card.find('[data-test=approve]').trigger('click')
    await flushPromises()
    vi.advanceTimersByTime(600)
    await flushPromises()

    expect(wrapper.find('[data-test=finding-c2]').exists()).toBe(true)
    expect(wrapper.find('[data-test=position]').text()).toBe('Review listing 2 of 2')
    expect(wrapper.text()).toContain('1 remaining')
    expect(wrapper.find('[data-test=source-description]').exists()).toBe(false)
    vi.useRealTimers()
  })
})
