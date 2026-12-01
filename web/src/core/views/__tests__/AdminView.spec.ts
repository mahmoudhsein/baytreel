import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import { useAuthStore } from '@/core/stores/auth'
import AdminView from '../AdminView.vue'

function json(status: number, body: unknown = {}) {
  return new Response(status === 204 ? null : JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const agency = {
  id: 'a1',
  name: 'Pilot agency',
  slug: 'pilot',
  status: 'active',
  members: 2,
  products: ['fix'],
  createdAt: '2026-11-30T10:00:00Z',
  activeListings: 8595,
  openFindings: 412,
}

const source = {
  agencyId: 'a1',
  agencyName: 'Pilot agency',
  source: {
    id: 's1',
    name: 'Website',
    kind: 'website',
    enabled: true,
    permissionOnFile: true,
    healthy: false,
    expectedListings: 8590,
    lastCompleteRunAt: null,
    lastRun: {
      id: 'r1',
      startedAt: '2026-11-30T00:00:00Z',
      finishedAt: '2026-11-30T05:00:00Z',
      status: 'incomplete',
      found: 7000,
      created: 0,
      updated: 0,
      unchanged: 7000,
      failedPages: 300,
      mappingProblems: 0,
      missingFields: {},
      incompleteReasons: ['too_many_failed_pages'],
      layoutChanged: false,
      markedPossiblyRemoved: 0,
      markedRemoved: 0,
    },
  },
}

const deadJob = {
  id: 'j1',
  agencyId: 'a1',
  type: 'core.sync_source',
  status: 'dead',
  attempts: 3,
  maxAttempts: 3,
  lastError: 'timeout',
  createdAt: '2026-11-30T00:00:00Z',
  runAfter: '2026-11-30T00:00:00Z',
  finishedAt: null,
}

const impersonation = {
  id: 'i1',
  agencyId: 'a1',
  agencyName: 'Pilot agency',
  reason: 'Agency asked about a flagged listing',
  startedAt: '2026-12-01T10:00:00Z',
  expiresAt: '2026-12-01T11:00:00Z',
}

/** Answers like the API, by method and path. */
function fakeApi(calls: string[]) {
  return vi.fn<(url: string, init?: RequestInit) => Promise<Response>>((url, init) => {
    const key = `${init?.method ?? 'GET'} ${url}`
    calls.push(key)
    if (key === 'GET /api/admin/agencies') return Promise.resolve(json(200, [agency]))
    if (key === 'GET /api/admin/sources') return Promise.resolve(json(200, [source]))
    if (key === 'GET /api/admin/jobs?status=dead') return Promise.resolve(json(200, [deadJob]))
    if (key === 'POST /api/admin/jobs/j1/retry') return Promise.resolve(json(204))
    if (key === 'POST /api/admin/sources/s1/sync')
      return Promise.resolve(json(409, { errorCode: 'sync_already_queued' }))
    if (key === 'PUT /api/admin/agencies/a1/products/studio') return Promise.resolve(json(204))
    if (key === 'POST /api/admin/agencies/a1/impersonation') {
      const reason = (JSON.parse(String(init?.body)) as { reason: string }).reason
      if (reason.length < 10)
        return Promise.resolve(json(400, { errors: { reason: ['too_short'] } }))
      return Promise.resolve(json(201, impersonation))
    }
    return Promise.resolve(json(404))
  })
}

describe('AdminView', () => {
  let calls: string[]

  beforeEach(() => {
    setActivePinia(createPinia())
    calls = []
    vi.stubGlobal('fetch', fakeApi(calls))
  })

  afterEach(() => vi.unstubAllGlobals())

  const mountView = () => mount(AdminView, { global: { plugins: [i18n] } })

  it('lists agencies with their listings and findings, and turns a product on', async () => {
    const wrapper = mountView()
    await flushPromises()

    const row = wrapper.find('[data-test=agencies] tbody tr')
    expect(row.text()).toContain('Pilot agency')
    expect(row.text()).toContain('8,595')
    expect(row.text()).toContain('412')

    await row.findAll('input[type=checkbox]')[1]!.setValue(true)
    await flushPromises()
    expect(calls).toContain('PUT /api/admin/agencies/a1/products/studio')
  })

  it('shows source health and the API error when a sync is already queued', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()

    const text = wrapper.find('[data-test=sources]').text()
    expect(text).toContain('Unhealthy')
    expect(text).toContain('Incomplete')
    expect(text).toContain('too_many_failed_pages')

    await wrapper.find('[data-test=sync-s1]').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('A sync of this source is already queued or running.')
  })

  it('refuses source settings that are not JSON before calling the API', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()

    await wrapper.find('#source-config').setValue('{ not json')
    await wrapper.find('[data-test=create-source]').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=config-error]').text()).toBe('The settings are not valid JSON.')
    expect(calls.some((c) => c.startsWith('POST /api/admin/agencies/'))).toBe(false)
  })

  it('opens a support view only with a reason', async () => {
    const auth = useAuthStore()
    auth.me = {
      id: 'u1',
      phoneNumber: '+96170000000',
      name: null,
      language: 'en',
      isPlatformAdmin: true,
      agencies: [],
    }
    const wrapper = mountView()
    await flushPromises()

    await wrapper.find('[data-test=support-a1]').trigger('click')
    await wrapper.find('[data-test=support-form] textarea').setValue('look')
    await wrapper.find('[data-test=support-form]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test=support-form]').text()).toContain('Too short')
    expect(auth.impersonation).toBeNull()

    await wrapper.find('[data-test=support-form] textarea').setValue(impersonation.reason)
    await wrapper.find('[data-test=support-form]').trigger('submit')
    await flushPromises()
    expect(auth.impersonation?.agencyName).toBe('Pilot agency')
    expect(wrapper.find('[data-test=support-started]').exists()).toBe(true)
  })

  it('retries a dead job', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-jobs]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=jobs]').text()).toContain('core.sync_source')

    await wrapper.find('[data-test=retry-j1]').trigger('click')
    await flushPromises()

    expect(calls).toContain('POST /api/admin/jobs/j1/retry')
    expect(wrapper.find('[data-test=no-jobs]').exists()).toBe(true)
  })
})
