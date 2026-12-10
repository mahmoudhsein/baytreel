import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import StudioDraftsView from '../StudioDraftsView.vue'

function respond(body: unknown, status = 200) {
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>(() =>
      Promise.resolve(
        new Response(JSON.stringify(body), {
          status,
          headers: { 'Content-Type': 'application/json' },
        }),
      ),
    ),
  )
}

const page = { template: '<div />' }
const router = createRouter({
  history: createMemoryHistory(),
  routes: [
    { path: '/studio', name: 'studio-drafts', component: page },
    { path: '/studio/new', name: 'studio-new', component: page },
    { path: '/studio/drafts/:id', name: 'studio-draft', component: page },
  ],
})

const counts = { toReview: 0, held: 0, approved: 0, exported: 0 }

describe('Studio drafts', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows an empty inbox with its filters and no address when the agency has none', async () => {
    respond({ inboxAddress: null, counts, items: [] })
    const wrapper = mount(StudioDraftsView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=drafts-empty]').text()).toContain('New listings')
    expect(wrapper.find('[data-test=drafts-inbox]').exists()).toBe(false)
    expect(wrapper.findAll('.chip').map((c) => c.text())).toEqual([
      'To review 0',
      'Held 0',
      'Approved 0',
      'Exported 0',
    ])
  })

  it('shows the forwarding address with a copy button and lists drafts by filter', async () => {
    respond({
      inboxAddress: 'demo@in.baytreel.com',
      counts: { ...counts, toReview: 1, approved: 1 },
      items: [
        { id: '1', title: 'Apartment in Badaro', from: 'Rami H.', status: 'to_review', receivedAt: '2026-12-10T10:00:00Z' },
        { id: '2', title: 'Villa in Beit Mery', from: 'Karim J.', status: 'approved', receivedAt: '2026-12-09T10:00:00Z' },
      ],
    })
    const wrapper = mount(StudioDraftsView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=drafts-inbox]').text()).toContain('demo@in.baytreel.com')
    expect(wrapper.findAll('[data-test=drafts-list] li')).toHaveLength(2)

    await wrapper.find('[data-test=drafts-filter-approved]').trigger('click')
    const rows = wrapper.findAll('[data-test=drafts-list] li')
    expect(rows).toHaveLength(1)
    expect(rows[0]!.text()).toContain('Villa in Beit Mery')
  })

  it('shows an error when the drafts cannot be loaded', async () => {
    respond({ title: 'x' }, 500)
    const wrapper = mount(StudioDraftsView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=drafts-error]').exists()).toBe(true)
  })

  it('deletes a draft after a confirm that says what goes with it, and refreshes the list', async () => {
    const seen: Array<{ url: string; method: string }> = []
    const queue: Array<[number, unknown]> = [
      [200, { inboxAddress: null, counts: { ...counts, toReview: 1 }, items: [{ id: '1', title: 'Apartment in Badaro', from: '', status: 'to_review', receivedAt: '2026-12-10T10:00:00Z' }] }],
      [204, null],
      [200, { inboxAddress: null, counts, items: [] }],
    ]
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input, init) => {
        seen.push({ url: String(input), method: init?.method ?? 'GET' })
        const [status, body] = queue.shift() ?? [200, {}]
        return Promise.resolve(
          new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }),
        )
      }),
    )
    const wrapper = mount(StudioDraftsView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=confirm-dialog]').exists()).toBe(false)
    await wrapper.find('[data-test=draft-delete-1]').trigger('click')
    const dialog = wrapper.find('[data-test=confirm-dialog]')
    expect(dialog.text()).toContain('Delete this draft?')
    expect(dialog.text()).toContain('Apartment in Badaro')

    await wrapper.find('[data-test=confirm-cancel]').trigger('click')
    expect(wrapper.find('[data-test=confirm-dialog]').exists()).toBe(false)
    expect(seen).toHaveLength(1)

    await wrapper.find('[data-test=draft-delete-1]').trigger('click')
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()

    expect(seen[1]).toEqual({ url: '/api/studio/drafts/1', method: 'DELETE' })
    expect(wrapper.find('[data-test=drafts-empty]').exists()).toBe(true)
    expect(wrapper.find('[data-test=confirm-dialog]').exists()).toBe(false)
  })
})
