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

const sizeGroup = {
  checkCode: 'size_format',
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
    currentValue: '175 sqm',
    suggestedValue: '175 m²',
    params: { part: 'true', quote: '175 sqm' },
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
  ...sizeGroup,
  checkCode: 'ai_typo',
  kind: 'likely',
  count: 30,
  listings: 30,
  example: {
    ...sizeGroup.example,
    field: 'title',
    currentValue: 'Paint houses',
    suggestedValue: 'Penthouses',
  },
  bulk: {
    mode: 'after_sample',
    unlocked: false,
    count: 30,
    sampleDecided: 8,
    sampleApproved: 8,
    sampleNeeded: 20,
  },
}

const vagueGroup = {
  ...sizeGroup,
  checkCode: 'vague_location',
  kind: 'verify',
  severity: 'missing',
  count: 16,
  listings: 16,
  example: {
    ...sizeGroup.example,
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
  groups: [sizeGroup, typoGroup, vagueGroup],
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
      { path: '/fix/report', name: 'fix-report', component: { template: '<p />' } },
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

  it('lists listings worst first and filters by kind and check', async () => {
    signIn('agent')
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
    answers['GET /api/fix/queue?kind=confirmed&code=title_format&page=1'] = () =>
      json(200, { ...page, items: [], total: 0 })

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')

    expect(wrapper.find('[data-test=summary]').text()).toContain('320')
    const row = wrapper.find('[data-test=queue-l1]')
    expect(row.text()).toContain('RH19950')
    expect(row.text()).toContain('1 serious')
    expect(row.attributes('href')).toBe('/fix/review/l1')
    expect(wrapper.find('[data-test=kind-confirmed]').text()).toContain('312')

    await wrapper.find('[data-test=kind-confirmed]').trigger('click')
    await wrapper.find('[data-test=check]').setValue('title_format')
    await flushPromises()

    expect(calls.map((c) => c.key)).toContain(
      'GET /api/fix/queue?kind=confirmed&code=title_format&page=1',
    )
    expect(wrapper.find('[data-test=empty]').text()).toContain('No listings match')
  })

  it('bulk-approves one confirmed check for managers, sends the count seen, and undoes', async () => {
    signIn('manager')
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
    answers['GET /api/fix/queue?kind=confirmed&page=1'] = () => json(200, empty)
    answers['GET /api/fix/queue?kind=confirmed&code=title_format&page=1'] = () => json(200, empty)
    answers['POST /api/fix/bulk-approve'] = () => {
      open = 0
      return json(200, { batchId: 'b1', approved: 312 })
    }
    answers['DELETE /api/fix/bulk/b1'] = () => {
      open = 312
      return json(204)
    }

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    await wrapper.find('[data-test=kind-confirmed]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=bulk]').exists()).toBe(false)

    await wrapper.find('[data-test=check]').setValue('title_format')
    await flushPromises()
    expect(wrapper.find('[data-test=bulk]').text()).toContain('312 confirmed')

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

  it('does not offer bulk approval to agents', async () => {
    signIn('agent')
    answers['GET /api/findings/summary'] = () =>
      json(200, {
        counts: [{ checkCode: 'title_format', kind: 'confirmed', severity: 'polish', count: 5 }],
        listings: 5,
      })
    const empty = { items: [], total: 0, page: 1, pageSize: 50 }
    answers['GET /api/fix/queue?page=1'] = () => json(200, empty)
    answers['GET /api/fix/queue?kind=confirmed&code=title_format&page=1'] = () => json(200, empty)

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    await wrapper.find('[data-test=kind-confirmed]').trigger('click')
    await wrapper.find('[data-test=check]').setValue('title_format')
    await flushPromises()
    expect(wrapper.find('[data-test=bulk]').exists()).toBe(false)
  })

  it('approves a suggestion, edits another value, undoes, and dismisses a verify finding with a reason', async () => {
    signIn('agent')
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
    await outdated().find('[data-test=reject]').trigger('click')
    await outdated().find('[data-test=reject-reason]').setValue('Owner confirmed')
    await outdated().find('[data-test=confirm-reject]').trigger('click')
    await flushPromises()
    expect(last()!.body).toEqual({ action: 'reject', reason: 'Owner confirmed' })
    expect(outdated().find('[data-test=status]').text()).toBe('Dismissed')

    expect(wrapper.find('[data-test=all-done]').exists()).toBe(true)
    expect(wrapper.find('[data-test=open-count]').text()).toBe('Nothing left to decide')
  })

  it('edits a structured field with a dropdown or a number box, and shows prices with $', async () => {
    signIn('agent')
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

  it('says what approving a finding without a value does', async () => {
    signIn('agent')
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
    expect(wrapper.find('[data-test=follow-up-hint]').text()).toContain('check and follow up')
  })

  it('shows the API field error when an edit is empty', async () => {
    signIn('manager')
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

  it('opens the next listing in the queue once everything is decided', async () => {
    signIn('agent')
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
      signIn('manager')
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

  it('exports a CSV split per agent and shows how many fixes are live', async () => {
    signIn('manager')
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
    signIn('manager')
    answers['GET /api/fix/exports'] = () => json(200, { waiting: 1, items: [] })
    answers['GET /api/fix/exports/pending'] = () => json(200, { total: 1, items: [] })
    const { wrapper } = await mountView(FixExportsView, '/fix/exports')
    expect(wrapper.find('[data-test=format-xlsx]').exists()).toBe(true)
    expect(wrapper.find('[data-test=by-agent]').exists()).toBe(false)
  })

  it('lets agents download exports but not create them', async () => {
    signIn('agent')
    answers['GET /api/fix/exports'] = () => json(200, { waiting: 2, items: [] })
    const { wrapper } = await mountView(FixExportsView, '/fix/exports')
    expect(wrapper.find('[data-test=create]').exists()).toBe(false)
    expect(wrapper.find('[data-test=managers-only]').exists()).toBe(true)
  })

  const assignment = (over: Record<string, unknown> = {}) => ({
    listingId: 'l1',
    assignedToUserId: null,
    assignedToName: null,
    assignedByName: null,
    assignedAt: null,
    reviewing: [],
    candidates: [{ userId: 'u1', name: 'Rana Khoury' }],
    ...over,
  })

  it('lets an agent take a free listing, shows who else has it open, and let it go', async () => {
    signIn('agent')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    answers['GET /api/fix/listings/l1/assignment'] = () => json(200, assignment())
    answers['POST /api/fix/listings/l1/presence'] = () =>
      json(200, [{ userId: 'u2', name: 'Maya Haddad' }])
    answers['PUT /api/fix/listings/l1/assignment'] = () =>
      json(200, assignment({ assignedToUserId: 'u1', assignedToName: 'Rana Khoury' }))

    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    const box = () => wrapper.find('[data-test=assignment]')
    expect(box().find('[data-test=assigned-to]').text()).toBe('Not assigned')
    expect(box().find('[data-test=reviewing]').text()).toBe('Maya Haddad has this listing open too')
    expect(box().find('[data-test=assign-select]').exists()).toBe(false)

    await box().find('[data-test=take]').trigger('click')
    await flushPromises()
    expect(calls.find((c) => c.key === 'PUT /api/fix/listings/l1/assignment')?.body).toEqual({
      userId: 'u1',
    })
    expect(box().find('[data-test=assigned-to]').text()).toBe('Assigned to you')
    expect(box().find('[data-test=take]').exists()).toBe(false)

    answers['PUT /api/fix/listings/l1/assignment'] = () => json(200, assignment())
    await box().find('[data-test=let-go]').trigger('click')
    await flushPromises()
    expect(last()!.body).toEqual({ userId: null })
    expect(box().find('[data-test=assigned-to]').text()).toBe('Not assigned')
    wrapper.unmount()
  })

  it('lets a manager give the listing to anyone on the team', async () => {
    signIn('manager')
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l1/findings?status=all'] = () => json(200, [titleFinding])
    answers['GET /api/fix/listings/l1/proposals'] = () => json(200, [])
    answers['GET /api/fix/listings/l1/assignment'] = () =>
      json(
        200,
        assignment({
          assignedToUserId: 'u2',
          assignedToName: 'Maya Haddad',
          candidates: [
            { userId: 'u1', name: 'Rana Khoury' },
            { userId: 'u2', name: 'Maya Haddad' },
          ],
        }),
      )
    answers['POST /api/fix/listings/l1/presence'] = () => json(200, [])
    answers['PUT /api/fix/listings/l1/assignment'] = () => json(200, assignment())

    const { wrapper } = await mountView(FixReviewView, '/fix/review/l1')
    const select = wrapper.find('[data-test=assign-select]')
    expect((select.element as HTMLSelectElement).value).toBe('u2')
    expect(select.findAll('option').map((o) => o.text())).toEqual([
      'Not assigned',
      'Me',
      'Maya Haddad',
    ])
    expect(wrapper.find('[data-test=reviewing]').exists()).toBe(false)

    await select.setValue('')
    await flushPromises()
    expect(calls.find((c) => c.key === 'PUT /api/fix/listings/l1/assignment')?.body).toEqual({
      userId: null,
    })
    wrapper.unmount()
  })

  it('shows who has each queued listing, filters to mine, and who is reviewing', async () => {
    signIn('agent')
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
        items: [
          { ...item, assignedToUserId: 'u1', assignedToName: 'Rana Khoury' },
          { ...item, listingId: 'l2', assignedToUserId: 'u2', assignedToName: 'Maya Haddad' },
          { ...item, listingId: 'l3' },
        ],
        total: 3,
        page: 1,
        pageSize: 50,
        reviewing: [
          { userId: 'u2', name: 'Maya Haddad' },
          { userId: 'u3', name: 'Karim' },
        ],
      })
    answers['GET /api/fix/queue?assigned=me&page=1'] = () =>
      json(200, { items: [], total: 0, page: 1, pageSize: 50, reviewing: [] })

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    expect(wrapper.find('[data-test=queue-l1] [data-test=assignee]').text()).toBe('You')
    expect(wrapper.find('[data-test=queue-l2] [data-test=assignee]').text()).toBe('Maya Haddad')
    expect(wrapper.find('[data-test=queue-l3] [data-test=assignee]').exists()).toBe(false)
    expect(wrapper.find('[data-test=reviewing]').text()).toBe(
      'Maya Haddad, Karim are reviewing too',
    )

    await wrapper.find('[data-test=assigned]').setValue('me')
    await flushPromises()
    expect(last()!.key).toBe('GET /api/fix/queue?assigned=me&page=1')
  })

  it('shows exported decisions as final', async () => {
    signIn('agent')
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
    signIn('agent')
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

  it('marks a group as different properties, and viewers only compare', async () => {
    signIn('agent')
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
    signIn('agent')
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

  it('starts an AI review on a sample for managers and shows how it goes', async () => {
    signIn('manager')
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
    answers['POST /api/fix/ai-review'] = () =>
      json(200, { ...done, id: 'r2', status: 'queued', limit: 25, listings: 0, completedAt: null })

    const { wrapper } = await mountView(FixOverviewView, '/fix/review')

    const card = wrapper.find('[data-test=ai-review]')
    expect(card.find('[data-test=ai-review-status]').text()).toContain(
      '120 listings checked, 14 new findings',
    )
    expect(card.text()).toContain('30 listings were skipped')
    expect(card.text()).toContain('2 listings got no answer')

    await card.find('[data-test=ai-review-limit]').setValue('25')
    await card.find('[data-test=ai-review-start]').trigger('click')
    await flushPromises()

    expect(last()).toEqual({ key: 'POST /api/fix/ai-review', body: { limit: 25 } })
    expect(wrapper.find('[data-test=ai-review-status]').text()).toContain(
      'Getting the listings ready',
    )
    expect(wrapper.find('[data-test=ai-review-start]').exists()).toBe(false)
  })

  it('shows agents the AI review without the start button, and why one stopped', async () => {
    signIn('agent')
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
    const { wrapper } = await mountView(FixOverviewView, '/fix/review')

    expect(wrapper.find('[data-test=ai-review-status]').text()).toContain(
      'monthly AI budget is used up',
    )
    expect(wrapper.find('[data-test=ai-review-start]').exists()).toBe(false)
  })

  it('tags AI-reviewed listings and filters by them', async () => {
    signIn('agent')
    answers['GET /api/findings/summary'] = () => json(200, { counts: [], listings: 1 })
    const item = {
      listingId: 'l1',
      ref: 'RH19950',
      title: listing.title,
      openFindings: 1,
      serious: 0,
      missing: 0,
      polish: 1,
      aiReviewed: true,
    }
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, {
        items: [item, { ...item, listingId: 'l2', aiReviewed: false }],
        total: 2,
        page: 1,
        pageSize: 50,
      })
    answers['GET /api/fix/queue?aiReviewed=false&page=1'] = () =>
      json(200, { items: [], total: 0, page: 1, pageSize: 50 })

    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')

    expect(wrapper.find('[data-test=queue-l1] [data-test=ai-reviewed-tag]').text()).toBe(
      'AI reviewed',
    )
    expect(wrapper.find('[data-test=queue-l2] [data-test=ai-reviewed-tag]').exists()).toBe(false)

    await wrapper.find('[data-test=ai-reviewed]').setValue('no')
    await flushPromises()
    expect(last()!.key).toBe('GET /api/fix/queue?aiReviewed=false&page=1')
  })

  it('filters the queue by the agent named in REFs', async () => {
    signIn('agent')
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
    signIn('agent')
    answers['GET /api/fix/queue?page=1'] = () =>
      json(200, { items: [], total: 0, page: 1, pageSize: 50, agents: [] })
    const { wrapper } = await mountView(FixQueueView, '/fix/review/listings')
    expect(wrapper.find('[data-test=agent]').exists()).toBe(false)
  })

  it('opens the review home with totals, progress and issue groups with an example', async () => {
    signIn('agent')
    answers['GET /api/fix/overview'] = () => json(200, overview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])

    const { wrapper } = await mountView(FixOverviewView, '/fix/review')

    const totals = wrapper.find('[data-test=totals]').text()
    expect(totals).toContain('1,240')
    expect(totals).toContain('860')
    expect(wrapper.find('[data-test=progress]').text()).toContain('128 of 500 handled')
    expect(wrapper.find('[data-test=progress]').text()).toContain('25%')
    expect(wrapper.find('[data-test=tab-confirmed]').attributes('aria-selected')).toBe('true')
    expect(wrapper.find('[data-test=tab-confirmed]').text()).toContain('326 changes left')

    const card = wrapper.find('[data-test=group-confirmed-size_format]')
    expect(card.text()).toContain('Size written differently')
    expect(card.text()).toContain('CD143282')
    expect(card.text()).toContain('175 sqm')
    expect(card.text()).toContain('175 m²')
    expect(card.text()).toContain('in 230 listings')
    expect(card.find('[data-test=review-size_format]').attributes('href')).toBe(
      '/fix/review/issues/confirmed/size_format',
    )
    expect(card.find('[data-test=see-size_format]').attributes('href')).toBe(
      '/fix/review/listings?kind=confirmed&code=size_format',
    )
    // Approving all is for managers and owners.
    expect(card.find('[data-test=approve-all-size_format]').exists()).toBe(false)
    expect(wrapper.find('[data-test=history-empty]').exists()).toBe(true)

    await wrapper.find('[data-test=tab-verify]').trigger('click')
    const vague = wrapper.find('[data-test=group-verify-vague_location]')
    expect(vague.text()).toContain('“Other in Batroun”')
    expect(wrapper.find('[data-test=group-confirmed-size_format]').exists()).toBe(false)
  })

  it('approves a sure group at once for managers, sending the count and kind, and undoes', async () => {
    signIn('manager')
    answers['GET /api/fix/overview'] = () => json(200, overview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])
    answers['POST /api/fix/bulk-approve'] = () => json(200, { batchId: 'b1', approved: 326 })
    answers['DELETE /api/fix/bulk/b1'] = () => json(200, { batchId: 'b1', approved: 326 })

    const { wrapper } = await mountView(FixOverviewView, '/fix/review')
    await wrapper.find('[data-test=approve-all-size_format]').trigger('click')
    expect(wrapper.find('[data-test=confirm]').text()).toContain('A rule proves each one')
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()

    expect(calls.find((c) => c.key === 'POST /api/fix/bulk-approve')!.body).toEqual({
      code: 'size_format',
      expectedCount: 326,
      kind: 'confirmed',
    })
    expect(wrapper.find('[data-test=bulk-done]').text()).toContain('326 approved')
    await wrapper.find('[data-test=bulk-undo]').trigger('click')
    await flushPromises()
    expect(calls.map((c) => c.key)).toContain('DELETE /api/fix/bulk/b1')
  })

  it('keeps a likely group one by one until its sample is approved', async () => {
    signIn('manager')
    answers['GET /api/fix/overview'] = () => json(200, overview)
    answers['GET /api/fix/decisions?limit=15'] = () => json(200, [])

    const { wrapper } = await mountView(FixOverviewView, '/fix/review')
    await wrapper.find('[data-test=tab-likely]').trigger('click')

    const card = wrapper.find('[data-test=group-likely-ai_typo]')
    expect(card.find('[data-test=approve-all-ai_typo]').exists()).toBe(false)
    expect(card.find('[data-test=unlock-hint]').text()).toContain('Decide 12 more one by one')
    expect(card.find('[data-test=unlock-hint]').text()).toContain('8 of 8 approved so far')
  })

  it('shows the review history and undoes a decision from it', async () => {
    signIn('agent')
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
    // Agents can't undo a bulk approval, only their own kind of decision.
    expect(bulk.find('[data-test=undo-b1]').exists()).toBe(false)
    const single = wrapper.find('[data-test=decision-f1]')
    expect(single.text()).toContain('Kept as is')
    expect(single.text()).toContain('RH19950')
    await single.find('[data-test=undo-f1]').trigger('click')
    await flushPromises()
    expect(calls.map((c) => c.key)).toContain('DELETE /api/fix/findings/f1/decision')
  })

  it('reviews a group one finding at a time and moves on after a decision', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    signIn('agent')
    const contact = {
      ...titleFinding,
      id: 'c1',
      checkCode: 'contact_in_text',
      field: 'description',
      currentValue: 'Call 81••••60',
      suggestedValue: '',
      params: { part: 'true', what: 'phone', lines: '1' },
    }
    answers[
      'GET /api/findings?status=open&code=contact_in_text&kind=confirmed&page=1&pageSize=100'
    ] = () =>
      json(200, {
        items: [contact, { ...contact, id: 'c2', listingId: 'l2', listingRef: 'RH2' }],
        total: 2,
        page: 1,
        pageSize: 100,
      })
    answers['GET /api/listings/l1'] = () => json(200, listing)
    answers['GET /api/listings/l2'] = () => json(200, { ...listing, id: 'l2', ref: 'RH2' })
    answers['POST /api/fix/findings/c1/decision'] = () =>
      json(200, { ...proposal('c1', 'approved', ''), field: 'description' })

    const { wrapper } = await mountView(
      FixGroupView,
      '/fix/review/issues/confirmed/contact_in_text',
    )

    expect(wrapper.find('[data-test=position]').text()).toContain('1 of 2')
    const card = wrapper.find('[data-test=finding-c1]')
    expect(card.text()).toContain('phone number')
    expect(card.text()).toContain('In Description')
    expect(card.text()).toContain('Remove this text')
    expect(wrapper.find('[data-test=listing]').text()).toContain('Mar Mikhael')

    await card.find('[data-test=approve]').trigger('click')
    await flushPromises()
    vi.advanceTimersByTime(600)
    await flushPromises()

    expect(wrapper.find('[data-test=finding-c2]').exists()).toBe(true)
    expect(wrapper.find('[data-test=position]').text()).toContain('2 of 2')
    expect(wrapper.find('[data-test=position]').text()).toContain('1 left')
    vi.useRealTimers()
  })
})
