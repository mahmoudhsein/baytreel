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
  signUpCode: 'PILO-7K4Q9M',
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

const fileSource = {
  agencyId: 'a1',
  agencyName: 'Pilot agency',
  source: {
    id: 's2',
    name: 'Listings file',
    kind: 'file',
    enabled: true,
    permissionOnFile: false,
    healthy: false,
    expectedListings: null,
    lastCompleteRunAt: null,
    lastRun: null,
    fileUploadedAt: null,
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

/** Added by phone before sign-in moved to email. */
const phoneOnlyUser = {
  id: 'u9',
  phoneNumber: '+96171557121',
  name: 'Rami',
  createdAt: '2026-11-30T10:00:00Z',
  lastSignInAt: '2026-12-03T09:00:00Z',
  agencies: [{ id: 'a1', name: 'Pilot agency', role: 'staff' }],
}

/** Answers like the API, by method and path. */
const quote = {
  listings: 8595,
  lines: [
    { from: 1, upTo: 1000, listings: 1000, perListingUsd: 1.5, usd: 1500 },
    { from: 1001, upTo: 5000, listings: 4000, perListingUsd: 1, usd: 4000 },
    { from: 5001, upTo: null, listings: 3595, perListingUsd: 0.6, usd: 2157 },
  ],
  subtotalUsd: 7657,
  minimumUsd: 500,
  priceUsd: 7660,
}
const stages = (now: string) =>
  (['run', 'review', 'export', 'verify', 'report'] as const).map((stage, i, all) => ({
    stage,
    state: i < all.indexOf(now as (typeof all)[number]) ? 'done' : stage === now ? 'now' : 'todo',
  }))
const engagement = {
  id: 'e1',
  status: 'agreed',
  scope: 'Full cleanup',
  listings: 8595,
  quotedPriceUsd: 7660,
  agreedPriceUsd: 6000,
  includesReRun: true,
  notes: 'Pilot price',
  createdAt: '2026-12-07T10:00:00Z',
  closedAt: null,
  stages: stages('review'),
  closingReport: null,
}
/** Bodies the fake API received, by request. */
const bodies: Record<string, unknown> = {}

function fakeApi(calls: string[], options: { phoneOnly?: boolean } = {}) {
  /** The agency's Fix cleanup as the server holds it. */
  let fix: Record<string, unknown> = {
    activeListings: 8595,
    lastCompleteSyncAt: '2026-12-06T02:00:00Z',
    quote,
    current: null,
    past: [],
  }
  /** People still without a sign-in email. */
  let withoutEmail = options.phoneOnly ? [phoneOnlyUser] : []
  /** The file name the last upload completed with; the file source lists it from then on. */
  let uploadedName: string | null = null
  /** The website added through the form. */
  let added: { websiteUrl: string } | null = null
  /** The server's state after Sync now on the file source: queued until the list says otherwise. */
  let s2Syncing = false
  /** What the edit form saved for the website source. */
  let s1Edit: { name: string; testLimit: number | null } | null = null
  /** The agency's users and limit as the server holds them. */
  const users = {
    maxUsers: null as number | null,
    users: [
      {
        id: 'm1',
        userId: 'u1',
        email: 'owner@pilot.example',
        displayName: 'Owner' as string | null,
        role: 'staff',
        createdAt: '2026-11-30T10:00:00Z',
      },
      {
        id: 'm2',
        userId: 'u2',
        email: 'rana@pilot.example',
        displayName: 'Rana' as string | null,
        role: 'staff',
        createdAt: '2026-12-01T10:00:00Z',
      },
    ],
  }
  return vi.fn<(url: string, init?: RequestInit) => Promise<Response>>((url, init) => {
    const key = `${init?.method ?? 'GET'} ${url}`
    calls.push(key)
    if (init?.body && typeof init.body === 'string') bodies[key] = JSON.parse(init.body)
    if (key === 'GET /api/admin/agencies/a1/fix') return Promise.resolve(json(200, fix))
    if (key === 'GET /api/admin/agencies/a1/users') return Promise.resolve(json(200, users))
    if (key === 'POST /api/admin/agencies/a1/users/m2/password')
      return Promise.resolve(json(200, { temporaryPassword: 'K7M2Q9XRT4PZ' }))
    if (key === 'POST /api/admin/agencies/a1/code')
      return Promise.resolve(json(200, { signUpCode: 'PILO-NEW222' }))
    if (key === 'PUT /api/admin/agencies/a1/users/limit') {
      const { maxUsers } = JSON.parse(String(init?.body)) as { maxUsers: number | null }
      if (maxUsers !== null && maxUsers < users.users.length)
        return Promise.resolve(json(409, { errorCode: 'user_limit_below_users' }))
      users.maxUsers = maxUsers
      return Promise.resolve(json(200, users))
    }
    if (key === 'DELETE /api/admin/agencies/a1/users/m2') {
      users.users = users.users.filter((u) => u.id !== 'm2')
      return Promise.resolve(new Response(null, { status: 204 }))
    }
    if (key === 'POST /api/admin/agencies/a1/fix/engagements') {
      fix = { ...fix, current: engagement }
      return Promise.resolve(json(200, fix))
    }
    if (key === 'POST /api/admin/agencies/a1/fix/engagements/e1/close') {
      fix = {
        ...fix,
        current: null,
        past: [{ ...engagement, status: 'closed', closedAt: '2026-12-20T10:00:00Z' }],
      }
      return Promise.resolve(json(200, fix))
    }
    if (key === 'GET /api/admin/agencies') return Promise.resolve(json(200, [agency]))
    if (key === 'POST /api/admin/agencies') {
      const body = JSON.parse(String(init?.body)) as { name: string; maxUsers: number | null }
      if (body.maxUsers !== null && body.maxUsers < 1)
        return Promise.resolve(json(400, { errors: { maxUsers: ['out_of_range'] } }))
      return Promise.resolve(
        json(201, { ...agency, id: 'a2', name: body.name, members: 0, signUpCode: 'NEWA-7K4Q9M' }),
      )
    }
    if (key === 'GET /api/admin/users/without-email')
      return Promise.resolve(json(200, withoutEmail))
    if (key === 'PUT /api/admin/users/u9/email') {
      const email = (JSON.parse(String(init?.body)) as { email: string }).email
      if (email === 'taken@agency.com')
        return Promise.resolve(json(409, { errorCode: 'email_taken' }))
      withoutEmail = []
      return Promise.resolve(json(200, { id: 'u9', email, name: 'Rami' }))
    }
    if (key === 'GET /api/admin/sources') {
      const file = uploadedName
        ? {
            ...fileSource,
            source: {
              ...fileSource.source,
              fileUploadedAt: '2026-12-02T10:00:00Z',
              fileName: uploadedName,
            },
          }
        : fileSource
      const fileRow = { ...file, source: { ...file.source, syncing: s2Syncing } }
      const site = s1Edit ? { ...source, source: { ...source.source, ...s1Edit } } : source
      const website = added && {
        agencyId: 'a1',
        agencyName: 'Pilot agency',
        source: {
          ...source.source,
          id: 's3',
          name: 'agency.example',
          lastRun: null,
          expectedListings: null,
        },
      }
      return Promise.resolve(json(200, website ? [site, fileRow, website] : [site, fileRow]))
    }
    if (key === 'POST /api/admin/agencies/a1/sources') {
      // Only the address (and an API's key) goes to the API, trimmed.
      const apiBody = JSON.stringify({
        kind: 'api',
        apiUrl: 'https://api.agency.example/listings',
        apiKey: 'k-123',
      })
      if (init?.body === apiBody) return Promise.resolve(json(201, {}))
      if (init?.body === JSON.stringify({ kind: 'file' }))
        return Promise.resolve(json(201, { id: 's2', name: 'Listings file' }))
      if (init?.body !== JSON.stringify({ kind: 'website', websiteUrl: 'www.agency.example' }))
        return Promise.resolve(json(400, { errors: { websiteUrl: ['invalid_url'] } }))
      added = JSON.parse(String(init.body)) as { websiteUrl: string }
      return Promise.resolve(json(201, {}))
    }
    if (key === 'POST /api/admin/sources/s3/sync') return Promise.resolve(json(202))
    if (key === 'POST /api/admin/sources/s2/file')
      return Promise.resolve(
        json(200, {
          key: 'agencies/a1/imports/s2/f.jsonl',
          uploadUrl: 'https://storage.test/put',
          contentType: 'application/x-ndjson',
          maxBytes: 1000,
        }),
      )
    if (key === 'PUT https://storage.test/put') return Promise.resolve(json(200))
    if (key === 'POST /api/admin/sources/s2/file/complete') {
      uploadedName = (JSON.parse(String(init?.body)) as { fileName: string }).fileName
      return Promise.resolve(json(202))
    }
    if (key === 'POST /api/admin/sources/s2/sync') {
      s2Syncing = true
      return Promise.resolve(json(202))
    }
    if (key === 'POST /api/admin/sources/s2/stop') {
      s2Syncing = false
      return Promise.resolve(json(204))
    }
    if (key === 'PUT /api/admin/sources/s2') return Promise.resolve(json(200, {}))
    if (key === 'PUT /api/admin/sources/s1') {
      s1Edit = JSON.parse(String(init?.body)) as { name: string; testLimit: number | null }
      return Promise.resolve(json(200, {}))
    }
    if (key === 'DELETE /api/admin/sources/s1')
      return Promise.resolve(json(200, { listingsDeleted: 7000 }))
    if (key === 'DELETE /api/admin/agencies/a1?confirmName=Pilot%20agency')
      return Promise.resolve(json(204))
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

  it('edits a source: its name and how many listings a test sync reads', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()

    await wrapper.find('[data-test=edit-s1]').trigger('click')
    await wrapper.find('[data-test=edit-source-name]').setValue('Agency website')
    await wrapper.find('[data-test=edit-source-limit]').setValue('100')
    await wrapper.find('[data-test=edit-source]').trigger('submit')
    await flushPromises()

    expect(calls).toContain('PUT /api/admin/sources/s1')
    expect(wrapper.find('[data-test=edit-source]').exists()).toBe(false)
    expect(wrapper.find('[data-test=limit-s1]').text()).toBe('First 100 only')
    expect(wrapper.find('[data-test=sources]').text()).toContain('Agency website')
  })

  it('deletes a source only after confirming', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()

    await wrapper.find('[data-test=delete-s1]').trigger('click')
    expect(calls).not.toContain('DELETE /api/admin/sources/s1')
    expect(wrapper.find('[data-test=delete-source]').text()).toContain('7,000')

    await wrapper.find('[data-test=confirm-delete-source]').trigger('click')
    await flushPromises()
    expect(calls).toContain('DELETE /api/admin/sources/s1')
    expect(wrapper.find('[data-test=delete-source]').exists()).toBe(false)
  })

  it('deletes an agency only once its name is typed', async () => {
    const wrapper = mountView()
    await flushPromises()

    await wrapper.find('[data-test=delete-agency-a1]').trigger('click')
    const confirm = wrapper.find('[data-test=confirm-delete-agency]')
    expect(confirm.attributes('disabled')).toBeDefined()
    await wrapper.find('[data-test=delete-agency-name]').setValue('Pilot')
    expect(confirm.attributes('disabled')).toBeDefined()
    await wrapper.find('[data-test=delete-agency-name]').setValue('Pilot agency')
    expect(confirm.attributes('disabled')).toBeUndefined()

    await wrapper.find('[data-test=delete-agency]').trigger('submit')
    await flushPromises()
    expect(calls).toContain('DELETE /api/admin/agencies/a1?confirmName=Pilot%20agency')
    expect(wrapper.find('[data-test=agency-deleted]').text()).toContain('Pilot agency')
  })

  it('uploads the file of a file source from Edit, and syncs it only on Sync now; Sync now becomes Stop', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=file-s2]').text()).toBe('No file uploaded yet')
    expect(wrapper.find('[data-test=sync-s2]').attributes('disabled')).toBeDefined()
    // A row has only Sync now, Edit and Delete.
    expect(wrapper.findAll('[data-test=sources] tbody tr')[1]!.findAll('button')).toHaveLength(3)
    expect(wrapper.find('[data-test=delete-s2]').classes()).toContain('btn-danger')

    await wrapper.find('[data-test=edit-s2]').trigger('click')
    const input = wrapper.find('[data-test=edit-source-file]')
    const file = new File(['{"format":"baytreel.listings.v1"}\n'], 'import.jsonl')
    Object.defineProperty(input.element, 'files', { value: [file] })
    await input.trigger('change')
    await wrapper.find('[data-test=edit-source]').trigger('submit')
    await flushPromises()

    expect(calls).toEqual(
      expect.arrayContaining([
        'POST /api/admin/sources/s2/file',
        'PUT https://storage.test/put',
        'POST /api/admin/sources/s2/file/complete',
      ]),
    )
    expect(wrapper.find('[data-test=upload-notice]').text()).toContain('Listings file')
    expect(calls).not.toContain('POST /api/admin/sources/s2/sync')
    expect(wrapper.find('[data-test=file-s2]').text()).toContain('import.jsonl')

    const sync = wrapper.find('[data-test=sync-s2]')
    expect(sync.attributes('disabled')).toBeUndefined()
    await sync.trigger('click')
    await flushPromises()
    expect(calls).toContain('POST /api/admin/sources/s2/sync')
    // While the server has the sync, Stop stands where Sync now was.
    expect(wrapper.find('[data-test=sync-s2]').exists()).toBe(false)

    await wrapper.find('[data-test=stop-s2]').trigger('click')
    await flushPromises()
    expect(calls).toContain('POST /api/admin/sources/s2/stop')
    expect(wrapper.find('[data-test=sync-s2]').text()).toBe('Sync now')
    expect(wrapper.find('[data-test=stop-s2]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('adds a file source with its file in one step', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()

    await wrapper.find('[data-test=open-create-source]').trigger('click')
    await wrapper.find('[data-test=source-kind]').setValue('file')
    await wrapper.find('[data-test=create-source]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test=create-source]').text()).toContain('Required.')
    expect(calls).not.toContain('POST /api/admin/agencies/a1/sources')

    const input = wrapper.find('[data-test=source-file]')
    Object.defineProperty(input.element, 'files', {
      value: [new File(['{"format":"baytreel.listings.v1"}\n'], 'import.jsonl')],
    })
    await input.trigger('change')
    await wrapper.find('[data-test=create-source]').trigger('submit')
    await flushPromises()

    expect(calls).toEqual(
      expect.arrayContaining([
        'POST /api/admin/agencies/a1/sources',
        'POST /api/admin/sources/s2/file',
        'POST /api/admin/sources/s2/file/complete',
      ]),
    )
    expect(wrapper.find('[data-test=file-s2]').text()).toContain('import.jsonl')
  })

  it('refuses a file over the size limit before uploading', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()

    await wrapper.find('[data-test=edit-s2]').trigger('click')
    const input = wrapper.find('[data-test=edit-source-file]')
    Object.defineProperty(input.element, 'files', {
      value: [new File(['x'.repeat(2000)], 'big.jsonl')],
    })
    await input.trigger('change')
    await wrapper.find('[data-test=edit-source]').trigger('submit')
    await flushPromises()

    expect(calls).not.toContain('PUT https://storage.test/put')
    expect(wrapper.text()).toContain('The file is too large.')
  })

  it('adds a website by its address only, and it can sync straight away', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=create-source]').exists()).toBe(false)
    await wrapper.find('[data-test=open-create-source]').trigger('click')
    expect(wrapper.find('#source-permission').exists()).toBe(false)
    expect(wrapper.find('#source-hour').exists()).toBe(false)
    expect(wrapper.find('#source-config').exists()).toBe(false)
    await wrapper.find('[data-test=source-kind]').setValue('website')
    await wrapper.find('[data-test=source-url]').setValue(' www.agency.example ')
    await wrapper.find('[data-test=create-source]').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=source-created]').text()).toContain('Press Sync now')
    // Nothing about readers: BaytReel works that out itself on the first sync.
    expect(wrapper.find('[data-test=sources]').text()).not.toMatch(/reader/i)
    const sync = wrapper.find('[data-test=sync-s3]')
    expect(sync.attributes('disabled')).toBeUndefined()
    await sync.trigger('click')
    await flushPromises()
    expect(calls).toContain('POST /api/admin/sources/s3/sync')
  })

  it('offers an API first: its address and key, nothing else', async () => {
    const wrapper = mountView()
    await wrapper.find('[data-test=tab-sources]').trigger('click')
    await flushPromises()
    await wrapper.find('[data-test=open-create-source]').trigger('click')

    const kinds = wrapper
      .findAll('[data-test=source-kind] option')
      .map((o) => o.attributes('value'))
    expect(kinds).toEqual(['api', 'website', 'file'])
    expect(wrapper.find('[data-test=source-url]').exists()).toBe(false)
    expect(wrapper.find('[data-test=source-api-key]').attributes('type')).toBe('password')
    await wrapper
      .find('[data-test=source-api-url]')
      .setValue(' https://api.agency.example/listings ')
    await wrapper.find('[data-test=source-api-key]').setValue(' k-123 ')
    await wrapper.find('[data-test=create-source]').trigger('submit')
    await flushPromises()

    expect(calls).toContain('POST /api/admin/agencies/a1/sources')
    expect(wrapper.find('[data-test=source-created]').text()).toContain('API added')
  })

  it('keeps the new-agency form closed until Add agency, and Cancel closes it', async () => {
    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.find('[data-test=create-agency]').exists()).toBe(false)
    await wrapper.find('[data-test=open-create-agency]').trigger('click')
    expect(wrapper.find('[data-test=create-agency]').exists()).toBe(true)
    await wrapper.find('[data-test=cancel-create-agency]').trigger('click')
    expect(wrapper.find('[data-test=create-agency]').exists()).toBe(false)
    expect(wrapper.find('[data-test=open-create-agency]').exists()).toBe(true)
  })

  it('creates an agency with a user limit and shows the code its people join with', async () => {
    const wrapper = mountView()
    await flushPromises()
    await wrapper.find('[data-test=open-create-agency]').trigger('click')

    const form = wrapper.find('[data-test=create-agency]')
    expect(form.find('[data-test=owner-email]').exists()).toBe(false)
    await form.find('#agency-name').setValue('New agency')
    await form.find('#agency-slug').setValue('new-agency')
    await form.find('[data-test=agency-max-users]').setValue('0')
    await form.trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('Out of range.')

    await wrapper.find('[data-test=agency-max-users]').setValue('3')
    await wrapper.find('[data-test=create-agency]').trigger('submit')
    await flushPromises()
    expect(bodies['POST /api/admin/agencies']).toEqual({
      name: 'New agency',
      slug: 'new-agency',
      products: ['fix'],
      maxUsers: 3,
    })
    const created = wrapper.find('[data-test=agency-created]')
    expect(created.text()).toContain('New agency was created')
    expect(created.text()).toContain('NEWA-7K4Q9M')
  })

  it('shows nothing about sign-in emails once everyone has one', async () => {
    const wrapper = mountView()
    await flushPromises()

    expect(calls).toContain('GET /api/admin/users/without-email')
    expect(wrapper.find('[data-test=sign-in-emails]').exists()).toBe(false)
  })

  it('gives a person added by phone a sign-in email', async () => {
    vi.stubGlobal('fetch', fakeApi(calls, { phoneOnly: true }))
    const wrapper = mountView()
    await flushPromises()

    const panel = wrapper.find('[data-test=sign-in-emails]')
    const person = panel.find('[data-test=user-u9]')
    expect(person.text()).toContain('Rami')
    expect(person.text()).toContain('+96171557121')
    expect(person.text()).toContain('Pilot agency')

    await person.find('[data-test=email]').setValue('taken@agency.com')
    await person.find('form').trigger('submit')
    await flushPromises()
    expect(person.text()).toContain('Another account already signs in with this email.')

    await person.find('[data-test=email]').setValue('rami@agency.com')
    await person.find('form').trigger('submit')
    await flushPromises()
    expect(calls).toContain('PUT /api/admin/users/u9/email')
    expect(wrapper.find('[data-test=user-u9]').exists()).toBe(false)
    expect(wrapper.find('[data-test=sign-in-emails]').text()).toContain(
      'Everyone can sign in by email now.',
    )
  })

  it('opens a support view only with a reason', async () => {
    const auth = useAuthStore()
    auth.me = {
      id: 'u1',
      email: 'person@agency.com',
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

  it('shows the agency code and its users against the limit, resets a password and frees a place', async () => {
    const calls: string[] = []
    vi.stubGlobal('fetch', fakeApi(calls))
    const wrapper = mountView()
    await flushPromises()
    expect(wrapper.find('[data-test=users-count-a1]').text()).toBe('2')

    await wrapper.find('[data-test=users-a1]').trigger('click')
    await flushPromises()
    const panel = () => wrapper.find('[data-test=agency-users]')
    expect(panel().find('[data-test=agency-code-value]').text()).toBe('PILO-7K4Q9M')
    expect(panel().find('[data-test=users-count]').text()).toBe('2 users')
    expect(panel().find('[data-test=user-m1]').text()).toContain('owner@pilot.example')
    expect(panel().find('[data-test=add-user]').exists()).toBe(false) // people join with the code

    await panel().find('[data-test=user-limit-input]').setValue('1')
    await panel().find('[data-test=user-limit]').trigger('submit')
    await flushPromises()
    expect(panel().find('[data-test=user-limit]').text()).toContain('more users than this limit')

    await panel().find('[data-test=user-limit-input]').setValue('2')
    await panel().find('[data-test=user-limit]').trigger('submit')
    await flushPromises()
    expect(bodies['PUT /api/admin/agencies/a1/users/limit']).toEqual({ maxUsers: 2 })
    expect(panel().find('[data-test=users-count]').text()).toBe('2 of 2 users')
    expect(wrapper.find('[data-test=users-count-a1]').text()).toBe('2 / 2')
    expect(panel().find('[data-test=users-full]').exists()).toBe(true)

    await panel().find('[data-test=reset-m2]').trigger('click')
    expect(calls).not.toContain('POST /api/admin/agencies/a1/users/m2/password')
    await panel().find('[data-test=reset-confirm-m2]').trigger('click')
    await flushPromises()
    expect(panel().find('[data-test=temporary-password]').text()).toContain('K7M2Q9XRT4PZ')

    await panel().find('[data-test=new-code]').trigger('click')
    expect(calls).not.toContain('POST /api/admin/agencies/a1/code')
    await panel().find('[data-test=new-code-confirm]').trigger('click')
    await flushPromises()
    expect(panel().find('[data-test=agency-code-value]').text()).toBe('PILO-NEW222')

    await panel().find('[data-test=remove-m2]').trigger('click')
    await panel().find('[data-test=remove-confirm-m2]').trigger('click')
    await flushPromises()
    expect(calls).toContain('DELETE /api/admin/agencies/a1/users/m2')
    expect(panel().find('[data-test=users-count]').text()).toBe('1 of 2 users')
    expect(panel().find('[data-test=users-full]').exists()).toBe(false)
  })

  it('quotes a Fix cleanup, records what was agreed, and closes it', async () => {
    const wrapper = mountView()
    await flushPromises()

    await wrapper.find('[data-test=fix-a1]').trigger('click')
    await flushPromises()
    const panel = () => wrapper.find('[data-test=fix-engagement]')
    expect(panel().find('[data-test=engagement-active-listings]').text()).toBe('8,595')
    expect(panel().find('[data-test=engagement-quote]').text()).toBe('$7,660')
    expect(panel().find('[data-test=engagement-quote-lines]').text()).toContain(
      'Listings 1,001–5,000',
    )
    expect(panel().find('[data-test=engagement-quote-lines]').text()).toContain('3,595 × $0.60')
    // The form starts from the quote.
    expect((panel().find('[data-test=engagement-price]').element as HTMLInputElement).value).toBe(
      '7660',
    )
    expect((panel().find('[data-test=engagement-scope]').element as HTMLInputElement).value).toBe(
      'Full cleanup',
    )

    await panel().find('[data-test=engagement-price]').setValue('6000')
    await panel().find('[data-test=engagement-re-run]').setValue(true)
    await panel().find('[data-test=engagement-notes]').setValue('Pilot price')
    await panel().find('[data-test=engagement-form]').trigger('submit')
    await flushPromises()
    expect(bodies['POST /api/admin/agencies/a1/fix/engagements']).toEqual({
      scope: 'Full cleanup',
      agreedPriceUsd: 6000,
      includesReRun: true,
      notes: 'Pilot price',
    })
    const current = panel().find('[data-test=engagement-current]')
    expect(current.text()).toContain('$6,000 agreed (quote $7,660) for 8,595 listings')
    expect(current.find('[data-test=stage-review]').attributes('aria-current')).toBe('step')
    expect(panel().find('[data-test=engagement-form]').exists()).toBe(false)

    await panel().find('[data-test=engagement-close]').trigger('click')
    expect(calls).not.toContain('POST /api/admin/agencies/a1/fix/engagements/e1/close')
    await panel().find('[data-test=engagement-confirm-finish]').trigger('click')
    await flushPromises()
    expect(bodies['POST /api/admin/agencies/a1/fix/engagements/e1/close']).toEqual({
      cancel: false,
    })
    expect(panel().find('[data-test=past-e1]').text()).toContain('Closed')
    // A new cleanup can be agreed again.
    expect(panel().find('[data-test=engagement-form]').exists()).toBe(true)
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
