import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { configureAuth } from '@/api/client'
import { useAuthStore } from '@/core/stores/auth'
import type { MemberRole } from '@/api/auth'
import FixLiveView from '../FixLiveView.vue'
import LiveCard from '../LiveCard.vue'
import FixReportView from '../FixReportView.vue'
import EngagementCard from '../EngagementCard.vue'

function json(status: number, body: unknown = {}) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function signIn(role: MemberRole = 'staff') {
  const auth = useAuthStore()
  auth.signIn({
    accessToken: 't',
    expiresAt: new Date(Date.now() + 60_000).toISOString(),
    me: {
      id: 'u1',
      email: 'rana@agency.example',
      name: 'Rana Khoury',
      language: 'en',
      isPlatformAdmin: false,
      agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role }],
    },
  })
  configureAuth({
    getToken: () => auth.accessToken,
    getAgencyId: () => auth.currentAgency?.id ?? null,
    onUnauthorized: () => auth.signOut(),
  })
}

const summary = {
  exported: 40,
  live: 25,
  notLive: 10,
  cannotCheck: 2,
  notCheckedYet: 3,
  checkedAt: '2026-12-07T02:00:00Z',
}

const fix = (id: string, extra: object = {}) => ({
  findingId: id,
  listingId: 'l1',
  listingRef: 'RH19950',
  listingUrl: 'https://agency.example/p/RH19950',
  checkCode: 'title_format',
  field: 'title',
  oldValue: 'APARTMENT/SALE/MAR MIKHAEL',
  newValue: 'Apartment for sale in Mar Mikhael',
  currentValue: 'APARTMENT/SALE/MAR MIKHAEL',
  liveCheck: 'not_live',
  exportedAt: '2026-12-05T10:00:00Z',
  appliedAt: null,
  ...extra,
})

async function mountWith(component: object, props: object = {}) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/fix/review', name: 'fix-queue', component: { template: '<p />' } },
      { path: '/fix/overview', name: 'fix-overview', component: { template: '<p />' } },
      { path: '/fix/live', name: 'fix-live', component: FixLiveView },
      { path: '/fix/report', name: 'fix-report', component: FixReportView },
      { path: '/listings/:id', name: 'listing', component: { template: '<p />' } },
    ],
  })
  await router.push('/fix/live')
  const wrapper = mount(component, { props, global: { plugins: [i18n, router] } })
  await flushPromises()
  return wrapper
}

describe('Fix verification', () => {
  let calls: string[]
  let answers: Record<string, () => Response>

  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    calls = []
    answers = {}
    vi.stubGlobal(
      'fetch',
      vi.fn((url: string) => {
        calls.push(url)
        const answer = answers[url]
        return Promise.resolve(answer ? answer() : json(404, { errorCode: 'not_found' }))
      }),
    )
    signIn()
  })

  afterEach(() => vi.unstubAllGlobals())

  it('shows how much of the export is live and links to the rest', async () => {
    const wrapper = await mountWith(LiveCard, { summary })

    expect(wrapper.find('[data-test=live-count]').text()).toBe('25 live')
    expect(wrapper.find('[data-test=not-live-count]').text()).toBe('10 not live yet')
    expect(wrapper.text()).toContain('3 waiting for the next sync')
    expect(wrapper.text()).toContain("2 can't be checked by a sync")
    expect(wrapper.text()).toContain('62%')
    expect(wrapper.find('[data-test=live-link]').text()).toContain('See the 10 fixes not live yet')
  })

  it('lists the fixes not live yet, then the live ones', async () => {
    answers['/api/fix/verification?status=not_live&limit=100'] = () =>
      json(200, { summary, items: [fix('f1')] })
    answers['/api/fix/verification?status=live&limit=100'] = () =>
      json(200, {
        summary,
        items: [
          fix('f2', {
            field: 'status',
            newValue: 'removed',
            currentValue: null,
            liveCheck: 'live',
            checkCode: 'near_duplicate',
          }),
        ],
      })

    const wrapper = await mountWith(FixLiveView)

    const row = wrapper.find('[data-test=fix-f1]')
    expect(row.text()).toContain('RH19950')
    expect(row.text()).toContain('Title format')
    expect(row.text()).toContain('Apartment for sale in Mar Mikhael')
    expect(row.find('a[target=_blank]').attributes('href')).toBe('https://agency.example/p/RH19950')
    expect(wrapper.find('[data-test=live-link]').exists()).toBe(false)

    await wrapper.find('[data-test=status-live]').trigger('click')
    await flushPromises()
    const removal = wrapper.find('[data-test=fix-f2]')
    expect(removal.text()).toContain('Take the listing down')
    expect(removal.text()).toContain('Gone from the site')
  })

  it('says when nothing was exported yet', async () => {
    answers['/api/fix/verification?status=not_live&limit=100'] = () =>
      json(200, {
        summary: { ...summary, exported: 0, live: 0, notLive: 0, cannotCheck: 0, notCheckedYet: 0 },
        items: [],
      })

    const wrapper = await mountWith(FixLiveView)

    expect(wrapper.find('[data-test=empty]').text()).toContain('Nothing exported yet')
    expect(wrapper.find('[data-test=live-card]').exists()).toBe(false)
  })

  it('prints the cleanup report with counts by check and a before and after', async () => {
    answers['/api/fix/report'] = () =>
      json(200, {
        generatedAt: '2026-12-07T09:00:00Z',
        firstDecisionAt: '2026-12-01T09:00:00Z',
        lastExportAt: '2026-12-05T10:00:00Z',
        totals: {
          listingsChecked: 1240,
          listingsWithFindings: 380,
          found: 520,
          open: 12,
          fixed: 430,
          kept: 78,
          removals: 4,
          exported: 400,
          live: 310,
        },
        checks: [
          {
            checkCode: 'title_format',
            kind: 'confirmed',
            found: 300,
            open: 0,
            fixed: 290,
            kept: 10,
            exported: 290,
            live: 250,
          },
        ],
        examples: [
          {
            listingRef: 'RH19950',
            checkCode: 'title_format',
            field: 'title',
            before: 'APARTMENT/SALE/MAR MIKHAEL',
            after: 'Apartment for sale in Mar Mikhael',
            live: true,
          },
        ],
      })
    const printed = vi.fn<() => void>()
    vi.stubGlobal('print', printed)

    const wrapper = await mountWith(FixReportView)

    expect(wrapper.find('[data-test=tiles]').text()).toContain('1,240')
    expect(wrapper.find('[data-test=summary]').text()).toContain(
      'Your team fixed 430 issues, and 310 of those fixes already show on the website.',
    )
    expect(wrapper.find('[data-test=summary]').text()).toContain(
      '4 duplicate listings are to be taken down.',
    )
    expect(wrapper.find('[data-test=summary]').text()).toContain(
      '12 issues still wait for a decision.',
    )
    const row = wrapper.find('[data-test=check-title_format]')
    expect(row.text()).toContain('Title format')
    expect(row.text()).toContain('290')
    const example = wrapper.find('[data-test=example]')
    expect(example.text()).toContain('APARTMENT/SALE/MAR MIKHAEL')
    expect(example.text()).toContain('Apartment for sale in Mar Mikhael')
    expect(example.text()).toContain('Live')

    await wrapper.find('[data-test=print]').trigger('click')
    expect(printed).toHaveBeenCalled()

    i18n.global.locale.value = 'ar'
    await flushPromises()
    expect(wrapper.find('[data-test=summary]').text()).toContain('صحّح فريقك')
  })

  const report = (live: number) => ({
    generatedAt: '2026-12-20T09:00:00Z',
    firstDecisionAt: '2026-12-01T09:00:00Z',
    lastExportAt: '2026-12-05T10:00:00Z',
    totals: {
      listingsChecked: 1240,
      listingsWithFindings: 380,
      found: 520,
      open: 0,
      fixed: 430,
      kept: 90,
      removals: 4,
      exported: 430,
      live,
    },
    checks: [],
    examples: [],
  })
  const engagement = (extra: object = {}) => ({
    id: 'e1',
    status: 'agreed',
    scope: 'Full cleanup',
    listings: 8595,
    quotedPriceUsd: null,
    agreedPriceUsd: null,
    includesReRun: false,
    notes: null,
    createdAt: '2026-12-01T10:00:00Z',
    closedAt: null,
    stages: [
      { stage: 'run', state: 'done' },
      { stage: 'review', state: 'done' },
      { stage: 'export', state: 'now' },
      { stage: 'verify', state: 'todo' },
      { stage: 'report', state: 'todo' },
    ],
    closingReport: null,
    ...extra,
  })

  it('shows the cleanup that was agreed and where it stands, without any price for agency users', async () => {
    answers['/api/fix/engagement'] = () => json(200, { current: engagement() })
    const wrapper = await mountWith(EngagementCard)

    expect(wrapper.find('[data-test=engagement]').text()).toContain('Full cleanup · 8,595 listings')
    expect(wrapper.find('[data-test=engagement-status]').text()).toBe('In progress')
    expect(wrapper.find('[data-test=stage-export]').attributes('aria-current')).toBe('step')
    expect(wrapper.find('[data-test=stage-run]').classes()).toContain('done')
    expect(wrapper.find('[data-test=engagement-price]').exists()).toBe(false)
  })

  it('shows a support view the agreed price (the API sends it only there), and nothing before a cleanup is agreed', async () => {
    setActivePinia(createPinia())
    signIn('viewer')
    answers['/api/fix/engagement'] = () =>
      json(200, { current: engagement({ agreedPriceUsd: 6000, includesReRun: true }) })
    const wrapper = await mountWith(EngagementCard)
    expect(wrapper.find('[data-test=engagement-price]').text()).toContain('Agreed price $6,000')
    expect(wrapper.text()).toContain('Includes a re-run')

    answers['/api/fix/engagement'] = () => json(200, { current: null })
    const empty = await mountWith(EngagementCard)
    expect(empty.find('[data-test=engagement]').exists()).toBe(false)
  })

  it("shows a closed cleanup's report as it stood, and today's numbers on request", async () => {
    answers['/api/fix/report'] = () => json(200, report(400))
    answers['/api/fix/engagement'] = () =>
      json(200, {
        current: engagement({
          status: 'closed',
          closedAt: '2026-12-15T10:00:00Z',
          closingReport: report(310),
        }),
      })
    const wrapper = await mountWith(FixReportView)

    expect(wrapper.find('[data-test=meta]').text()).toContain('Full cleanup · Closed on')
    expect(wrapper.find('[data-test=tiles]').text()).toContain('310')
    await wrapper.find('[data-test=toggle-live]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=tiles]').text()).toContain('400')
    expect(wrapper.find('[data-test=toggle-live]').text()).toBe(
      'See the report as it was at closing',
    )
  })
})
