import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import type { Publication, SocialAccount, SocialStatus } from '@/api/studio'
import StudioSharePanel from '../StudioSharePanel.vue'
import StudioPagesView from '../StudioPagesView.vue'

const page = { template: '<div />' }
const router = () =>
  createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/studio/pages', name: 'studio-pages', component: page },
      { path: '/studio/recent', name: 'studio-recent', component: page },
    ],
  })

const instagram: SocialAccount = { id: 'a1', platform: 'instagram', name: 'Demo Realty', username: 'demo', needsReconnect: false, connectedAt: '2026-12-24T10:00:00Z' }
const facebook: SocialAccount = { id: 'a2', platform: 'facebook', name: 'Demo Realty Page', username: null, needsReconnect: false, connectedAt: '2026-12-24T10:00:00Z' }
const queued = (over: Partial<Publication> = {}): Publication => ({
  id: 'pub1', postId: 'p1', platform: 'instagram', accountName: 'Demo Realty', status: 'queued', publishedUrl: null, error: null, errorDetail: null,
  createdAt: '2026-12-24T10:00:00Z', publishedAt: null, ...over,
})

type Call = { url: string; method: string; body: unknown }
/** Answers by address, so the order of the panel's calls doesn't matter. */
function stub(routes: Record<string, [number, unknown]>) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      const url = String(input)
      calls.push({ url, method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? JSON.parse(init.body) : init?.body })
      const hit = Object.entries(routes).find(([key]) => url.endsWith(key))
      const [status, body] = hit?.[1] ?? [404, { errorCode: 'not_found' }]
      return Promise.resolve(new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
    }),
  )
  return calls
}

const mountPanel = (platform: 'instagram' | 'facebook' | null = 'instagram', render = () => Promise.resolve([new Blob(['x'], { type: 'image/jpeg' })] as Blob[] | null)) =>
  mount(StudioSharePanel, {
    props: { postId: 'p1', platform, caption: 'Two bedrooms in Badaro', render },
    global: { plugins: [i18n, router()], stubs: { Teleport: true } },
  })

describe('Studio share panel', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.useRealTimers()
  })

  it('offers to connect when no page is connected, and sends the person to Zernio', async () => {
    const calls = stub({
      '/api/studio/social/status': [200, { canConnect: true, accounts: [] } satisfies SocialStatus],
      '/publications': [200, []],
      '/api/studio/social/connect-link': [200, { authUrl: 'https://connect.example/login' }],
    })
    const assign = vi.fn<(url: string) => void>()
    vi.stubGlobal('location', { origin: 'https://app.example', assign })
    const wrapper = mountPanel('instagram')
    await flushPromises()

    await wrapper.find('[data-test=share-publish]').trigger('click')
    await flushPromises()

    expect(calls.find((c) => c.url.endsWith('/connect-link'))?.body).toEqual({ platform: 'instagram', redirectUrl: 'https://app.example/studio/pages' })
    expect(assign).toHaveBeenCalledWith('https://connect.example/login')
  })

  it('shares to every connected page of the open format after the person confirms, then goes back to Share', async () => {
    vi.useFakeTimers()
    const calls = stub({
      '/api/studio/social/status': [200, { canConnect: true, accounts: [instagram, facebook] } satisfies SocialStatus],
      '/publications': [200, [queued({ status: 'published', publishedUrl: 'https://instagram.com/p/abc' })]],
      '/api/studio/social/images': [200, { id: 'img1', uploadUrl: 'https://storage.example/put', contentType: 'image/jpeg' }],
      'https://storage.example/put': [200, {}],
      '/api/studio/social/posts/p1/publish': [200, [queued()]],
    })
    const wrapper = mountPanel('instagram')
    await flushPromises()

    // One button only: no page choice, no status rows, no connected-pages link.
    expect(wrapper.findAll('input')).toHaveLength(0)
    expect(wrapper.find('[data-test=share-manage]').exists()).toBe(false)
    expect(wrapper.find('[data-test=share-publish]').text()).toBe('Share')
    // Nothing is sent until the person confirms.
    await wrapper.find('[data-test=share-publish]').trigger('click')
    expect(calls.some((c) => c.url.endsWith('/publish'))).toBe(false)
    expect(wrapper.find('[data-test=share-confirm-box]').text()).toContain('Demo Realty')
    expect(wrapper.find('[data-test=share-confirm-box]').text()).not.toContain('Demo Realty Page')
    await wrapper.find('[data-test=share-confirm]').trigger('click')
    await flushPromises()

    const publish = calls.find((c) => c.url.endsWith('/publish'))
    expect(publish?.body).toEqual({ targets: [{ accountId: 'a1', caption: 'Two bedrooms in Badaro', imageIds: ['img1'] }] })
    expect(calls.find((c) => c.url === 'https://storage.example/put')?.method).toBe('PUT')
    expect(wrapper.find('[data-test=share-publish]').text()).toBe('Sharing…')
    expect(wrapper.find('[data-test=share-publish]').attributes('disabled')).toBeDefined()

    await vi.advanceTimersByTimeAsync(5000)
    await flushPromises()
    expect(wrapper.find('[data-test=share-publish]').text()).toBe('Share')
    expect(wrapper.find('[data-test=share-open]').attributes('href')).toBe('https://instagram.com/p/abc')
    expect(wrapper.find('[data-test=share-error]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('shows a failure only for the share just made, not the history', async () => {
    vi.useFakeTimers()
    stub({
      '/api/studio/social/status': [200, { canConnect: true, accounts: [instagram] } satisfies SocialStatus],
      '/publications': [200, [queued({ id: 'old', status: 'failed', error: 'platform_failed' })]],
      '/api/studio/social/images': [200, { id: 'img1', uploadUrl: 'https://storage.example/put', contentType: 'image/jpeg' }],
      'https://storage.example/put': [200, {}],
      '/api/studio/social/posts/p1/publish': [200, [queued({ id: 'new' })]],
    })
    const wrapper = mountPanel('instagram')
    await flushPromises()
    expect(wrapper.find('[data-test=share-error]').exists()).toBe(false)
    expect(wrapper.find('[data-test=share-open]').exists()).toBe(false)

    await wrapper.find('[data-test=share-publish]').trigger('click')
    await wrapper.find('[data-test=share-confirm]').trigger('click')
    await flushPromises()
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>(() =>
        Promise.resolve(new Response(JSON.stringify([queued({ id: 'new', status: 'failed', error: 'duplicate_content', errorDetail: 'Same content within 24 hours.' })]), { status: 200, headers: { 'Content-Type': 'application/json' } })),
      ),
    )
    await vi.advanceTimersByTimeAsync(5000)
    await flushPromises()

    expect(wrapper.find('[data-test=share-error]').text()).toContain('last 24 hours')
    expect(wrapper.find('[data-test=share-error]').text()).toContain('Same content within 24 hours.')
    expect(wrapper.find('[data-test=share-publish]').text()).toBe('Share')
    wrapper.unmount()
  })

  it('says when the photos could not be drawn, and sends nothing', async () => {
    const calls = stub({
      '/api/studio/social/status': [200, { canConnect: true, accounts: [instagram] } satisfies SocialStatus],
      '/publications': [200, []],
    })
    const wrapper = mountPanel('instagram', () => Promise.resolve(null))
    await flushPromises()
    await wrapper.find('[data-test=share-publish]').trigger('click')
    await wrapper.find('[data-test=share-confirm]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=share-error]').exists()).toBe(true)
    expect(calls.some((c) => c.url.endsWith('/images'))).toBe(false)
  })

  it('is hidden for a story', async () => {
    stub({ '/api/studio/social/status': [200, { canConnect: true, accounts: [] }], '/publications': [200, []] })
    expect(mountPanel(null).find('[data-test=share-panel]').exists()).toBe(false)
  })

  it('shows a failed request instead of staying silent', async () => {
    stub({ '/api/studio/social/status': [500, { errorCode: 'social_connect_failed' }], '/publications': [200, []] })
    const wrapper = mountPanel('instagram')
    await flushPromises()

    expect(wrapper.find('[data-test=share-error]').text()).toContain('Zernio')
  })
})

describe('Connected pages', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('reads what was connected, lists it and disconnects after a confirmation', async () => {
    const calls = stub({
      '/api/studio/social/sync': [200, { canConnect: true, accounts: [{ ...instagram, needsReconnect: true }, facebook] } satisfies SocialStatus],
      '/api/studio/social/accounts/a2': [204, null],
    })
    const wrapper = mount(StudioPagesView, { global: { plugins: [i18n, router()], stubs: { Teleport: true } } })
    await flushPromises()

    expect(calls[0]!.url.endsWith('/sync')).toBe(true)
    expect(wrapper.findAll('[data-test=pages-item]')).toHaveLength(2)
    expect(wrapper.find('[data-test=pages-needs-reconnect]').exists()).toBe(true)
    await wrapper.findAll('[data-test=pages-disconnect]')[1]!.trigger('click')
    expect(calls.some((c) => c.method === 'DELETE')).toBe(false)
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()

    expect(calls.find((c) => c.method === 'DELETE')?.url.endsWith('/api/studio/social/accounts/a2')).toBe(true)
  })

  it('shows the error when the pages cannot be read', async () => {
    stub({
      '/api/studio/social/sync': [502, { errorCode: 'social_connect_failed' }],
      '/api/studio/social/status': [200, { canConnect: true, accounts: [] }],
    })
    const wrapper = mount(StudioPagesView, { global: { plugins: [i18n, router()] } })
    await flushPromises()

    expect(wrapper.find('[data-test=pages-error]').exists()).toBe(true)
  })
})
