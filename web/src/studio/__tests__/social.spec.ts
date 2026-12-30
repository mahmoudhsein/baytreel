import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import type { Post, PostsOverview } from '@/api/studio'
import StudioPostView from '../StudioPostView.vue'
import StudioSocialView from '../StudioSocialView.vue'
import StudioRecentPostsView from '../StudioRecentPostsView.vue'
import StudioNewPostView from '../StudioNewPostView.vue'
import { studioFeatures } from '../features'
import { fitPhoto } from '../coverImage'

const { renderCover, saveAs } = vi.hoisted(() => ({
  renderCover: vi.fn<(...args: unknown[]) => Promise<Blob>>(() => Promise.resolve(new Blob(['x'], { type: 'image/jpeg' }))),
  saveAs: vi.fn<(source: Blob | string, name: string) => void>(),
}))
vi.mock('../coverImage', async (original) => ({ ...(await original<typeof import('../coverImage')>()), renderCover, saveAs }))

const page = { template: '<div />' }

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/studio', name: 'studio-drafts', component: page },
      { path: '/studio/social', name: 'studio-social', component: StudioSocialView },
      { path: '/studio/social/new/:draftId', name: 'studio-post-new', component: StudioNewPostView },
      { path: '/studio/social/new/listing/:listingId', name: 'studio-post-new-listing', component: { template: '<p />' } },
      { path: '/studio/recent', name: 'studio-recent', component: StudioRecentPostsView },
      { path: '/studio/recent/:id', name: 'studio-post', component: StudioRecentPostsView },
      { path: '/studio/recent/:id/reel', name: 'studio-reel', component: page },
    ],
  })
}

const post: Post = {
  id: 'p1',
  draftId: 'd1',
  listingId: null,
  status: 'ready',
  formats: ['instagram_post'],
  captionEn: '2 bedrooms in Badaro. #Badaro',
  captionAr: 'غرفتا نوم في بدارو #بدارو',
  storyEn: null,
  storyAr: null,
  facebookEn: null,
  facebookAr: null,
  coverPhotoId: 'ph1',
  photos: [
    { id: 'ph1', status: 'ready', url: 'https://files.example/1.jpg' },
    { id: 'ph2', status: 'ready', url: 'https://files.example/2.jpg' },
  ],
  frame: {
    agencyNameEn: 'Demo Realty',
    agencyNameAr: 'ديمو',
    title: 'Apartment',
    location: 'Badaro',
    priceAmount: 210000,
    dealType: 'sale',
    primaryColor: null,
  },
  writerFailed: false,
  writerError: null,
  writerDetail: null,
  createdAt: '2026-12-10T10:00:00Z',
  updatedAt: '2026-12-10T10:00:00Z',
}

type Call = { url: string; method: string; body: unknown }
function stub(responses: Array<[number, unknown]>) {
  const calls: Call[] = []
  const queue = [...responses]
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      calls.push({
        url: String(input),
        method: init?.method ?? 'GET',
        body: typeof init?.body === 'string' ? JSON.parse(init.body) : undefined,
      })
      // The share panel on the post page reads the connected pages and shares; they aren't part of these scripted answers.
      const url = String(input)
      if (url.endsWith('/api/studio/social/status')) {
        return Promise.resolve(new Response(JSON.stringify({ canConnect: false, accounts: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } }))
      }
      if (url.endsWith('/publications')) {
        return Promise.resolve(new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } }))
      }
      const [status, body] = queue.shift() ?? [200, post]
      return Promise.resolve(
        new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }),
      )
    }),
  )
  return calls
}

describe('Studio social', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.useRealTimers()
  })

  it('lists approved listings, each opening its own new-post page', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [
        { id: 'd1', title: '2-bedroom apartment in Badaro', cover: 'https://files.example/1.jpg', approvedAt: '2026-12-10T10:00:00Z' },
        { id: 'd2', title: 'Land without photos', cover: null, approvedAt: '2026-12-10T10:00:00Z' },
      ],
      posts: [],
    }
    stub([[200, overview], [200, []], [200, overview]])
    const router = makeRouter()
    // The page beside the list is its own view, tested below; here only the navigation counts.
    router.addRoute({ path: '/studio/social/new/:draftId', name: 'studio-post-new', component: { template: '<p />' } })
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=social-source-listings]').attributes('aria-selected')).toBe('true')
    await wrapper.find('[data-test=social-source-drafts]').trigger('click')
    expect(wrapper.find('[data-test=social-listings]').text()).toContain('2-bedroom apartment in Badaro')
    expect(wrapper.find('[data-test=social-make-d2]').exists()).toBe(false)
    expect(wrapper.find('[data-test=step-choose]').attributes('aria-current')).toBe('step')
    expect(wrapper.find('[data-test=step-settings]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('[data-test=social-formats]').exists()).toBe(false)
    await wrapper.find('[data-test=social-make-d1]').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.name).toBe('studio-post-new')
    expect(router.currentRoute.value.params.draftId).toBe('d1')
  })

  it('moves through the steps on one page and lets staff go back to a step already reached', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: 'https://files.example/1.jpg', approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    stub([[200, overview], [200, overview], [200, post], [200, post], [200, post]])
    const router = makeRouter()
    router.removeRoute('studio-post-new')
    router.addRoute({ path: '/studio/social/new/:draftId', name: 'studio-post-new', component: StudioSocialView })
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    const shown = (test: string) => (wrapper.find(`[data-test=${test}]`).element as HTMLElement).style.display !== 'none'
    expect(wrapper.find('[data-test=step-settings]').attributes('aria-current')).toBe('step')
    expect(shown('new-settings')).toBe(true)
    expect(wrapper.find('[data-test=step-share]').attributes('disabled')).toBeDefined()

    await wrapper.find('[data-test=new-generate]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=step-share]').attributes('aria-current')).toBe('step')
    expect(wrapper.find('[data-test=new-preview]').exists()).toBe(true)
    expect(shown('new-settings')).toBe(false)

    await wrapper.find('[data-test=step-choose]').trigger('click')
    expect(shown('social-listings')).toBe(true)
    expect(wrapper.find('[data-test=step-share]').attributes('disabled')).toBeUndefined()
    await wrapper.find('[data-test=step-settings]').trigger('click')
    expect(shown('new-settings')).toBe(true)
  })

  it('defaults to My listings, searches them and opens one for a new post', async () => {
    vi.useFakeTimers()
    setActivePinia(createPinia())
    const overview: PostsOverview = { listings: [], posts: [] }
    const mine = [{ id: 'l1', title: 'Sea view flat', ref: 'R-1', location: 'Hamra', cover: null, category: 'apartment', dealType: 'rent', priceAmount: 900, priceCurrency: 'USD', pricePeriod: 'monthly' }]
    const calls = stub([[200, overview], [200, mine], [200, mine]])
    const router = makeRouter()
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=social-source-listings]').attributes('aria-selected')).toBe('true')
    expect(calls[1]?.url).toBe('/api/studio/posts/listings')
    expect(wrapper.find('[data-test=social-my-listings]').text()).toContain('Sea view flat')
    expect(wrapper.find('[data-test=social-my-listings]').text()).toContain('Apartment · Rent')
    expect(wrapper.find('[data-test=social-my-listings]').text()).toContain('$900 / month')

    await wrapper.find('[data-test=social-listing-search]').setValue('sea')
    await vi.advanceTimersByTimeAsync(400)
    await flushPromises()
    expect(calls[2]?.url).toBe('/api/studio/posts/listings?search=sea')

    await wrapper.find('[data-test=social-make-listing-l1]').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.name).toBe('studio-post-new-listing')
    expect(router.currentRoute.value.params.listingId).toBe('l1')
  })

  it('says so when nothing is approved yet', async () => {
    stub([[200, { listings: [], posts: [] }], [200, []]])
    const router = makeRouter()
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    await wrapper.find('[data-test=social-source-drafts]').trigger('click')
    expect(wrapper.find('[data-test=social-no-listings]').exists()).toBe(true)
  })

  it('shows the cover in its frame with the caption under it, as one card', async () => {
    stub([[200, post]])
    const router = makeRouter()
    await router.push('/studio/recent/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-cover]').text()).toContain('Demo Realty')
    expect(wrapper.find('[data-test=post-cover]').text()).toContain('$210,000')
    expect(wrapper.find('[data-test=post-caption]').text()).toContain('Badaro')
    expect(wrapper.findAll('.card')).toHaveLength(1)
    expect(wrapper.find('[data-test=post-info]').exists()).toBe(false)
    expect(wrapper.find('textarea').exists()).toBe(false)
  })

  it('fits a landscape cover into a portrait image without losing any edge', () => {
    expect(fitPhoto(1600, 1000, 1080, 1231)).toEqual({ x: 0, y: 278, width: 1080, height: 675 })
  })

  it('shows a known rental period and only the saved language; edits the caption from Recent posts', async () => {
    const rental: Post = { ...post, captionAr: null, frame: { ...post.frame, priceAmount: 900, dealType: 'rent', pricePeriod: 'monthly' } }
    const calls = stub([[200, rental], [200, { ...rental, captionEn: 'Edited locally' }]])
    const router = makeRouter()
    await router.push('/studio/recent/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test=post-cover]').text()).toContain('$900 / month')
    expect(wrapper.find('[data-test=post-lang-ar]').exists()).toBe(false)
    await wrapper.find('[data-test=post-edit-caption]').trigger('click')
    await wrapper.find('[data-test=post-edit-text]').setValue('Edited locally')
    await wrapper.find('[data-test=post-save-caption]').trigger('click')
    await flushPromises()
    expect(calls.find(c => c.method === 'PUT')?.body).toMatchObject({captionEn: 'Edited locally', captionAr: '', formats: ['instagram_post']})
    expect(wrapper.find('[data-test=post-caption]').text()).toContain('Edited locally')
  })

  it('hides the reel button for now', async () => {
    stub([[200, post]])
    const router = makeRouter()
    await router.push('/studio/recent/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-reel]').exists()).toBe(false)
    expect(wrapper.find('[data-test=post-reel-disabled]').exists()).toBe(false)

    studioFeatures.reels = true
    await flushPromises()
    expect(wrapper.find('[data-test=post-reel]').exists()).toBe(true)
    studioFeatures.reels = false
  })

  it('lets staff choose formats on the new-post page, follows the caption live, then generates', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    const ready: Post = { ...post, formats: ['instagram_post', 'instagram_story', 'facebook_post'], storyEn: 'Story text', facebookEn: 'Facebook text', facebookAr: 'نص فيسبوك' }
    const calls = stub([[200, overview], [200, ready], [200, ready]])
    const router = makeRouter()
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=new-settings]').text()).toContain('Post settings')
    expect(calls[1]).toMatchObject({ method: 'POST', url: '/api/studio/posts', body: { draftId: 'd1', formats: ['instagram_post', 'instagram_story', 'facebook_post'] } })
    expect((wrapper.find('[data-test=new-text-instagram_post-en]').element as HTMLTextAreaElement).value).toContain('Badaro')
    expect(wrapper.find('[data-test=new-text-facebook_post-en]').exists()).toBe(false)
    await wrapper.find('[data-test=new-check-facebook_post]').setValue(true)
    expect((wrapper.find('[data-test=new-text-facebook_post-en]').element as HTMLTextAreaElement).value).toBe('Facebook text')
    await wrapper.find('[data-test=new-check-instagram_post]').setValue(false)
    expect(wrapper.find('[data-test=new-text-instagram_post-en]').exists()).toBe(false)
    await wrapper.find('[data-test=new-lang-check-ar]').setValue(true)
    expect(wrapper.find('[data-test=new-language-ar]').classes()).toContain('on')
    expect((wrapper.find('[data-test=new-text-facebook_post-ar]').element as HTMLTextAreaElement).value).toBe('نص فيسبوك')
    await wrapper.find('[data-test=new-text-facebook_post-en]').setValue('Edited Facebook')
    await wrapper.find('[data-test=new-generate]').trigger('click')
    await flushPromises()

    expect(calls[2]).toMatchObject({ method: 'PUT', url: '/api/studio/posts/p1', body: { facebookEn: 'Edited Facebook', facebookAr: 'نص فيسبوك', storyEn: null, captionEn: null, formats: ['facebook_post'] } })
    expect(router.currentRoute.value.name).not.toBe('studio-post')
    expect(wrapper.find('[data-test=new-preview]').exists()).toBe(true)
    expect(wrapper.find('[data-test=post-download]').exists()).toBe(true)
    wrapper.unmount()
    expect(calls.some((c) => c.method === 'DELETE')).toBe(false)
  })

  it('opens with blank captions and only calls the writer on an explicit click', async () => {
    vi.useFakeTimers()
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    const blank: Post = { ...post, captionEn: null, captionAr: null }
    const calls = stub([[200, overview], [200, blank], [200, { ...blank, status: 'writing' }], [200, post]])
    const router = makeRouter()
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test=new-again]').text()).toBe('Generate captions')
    expect((wrapper.find('[data-test=new-text-instagram_post-en]').element as HTMLTextAreaElement).value).toBe('')
    expect(wrapper.find('[data-test=new-generate]').attributes('disabled')).toBeDefined()
    expect(calls.some(c => c.url.endsWith('/rewrite'))).toBe(false)
    await wrapper.find('[data-test=new-again]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=new-again]').attributes('disabled')).toBeDefined()
    expect(calls.filter(c => c.url.endsWith('/rewrite'))).toHaveLength(1)
    await vi.advanceTimersByTimeAsync(2000)
    await flushPromises()
    expect((wrapper.find('[data-test=new-text-instagram_post-en]').element as HTMLTextAreaElement).value).toContain('Badaro')
    wrapper.unmount()
  })

  it('removes the unused post when leaving without Preview', async () => {
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    const calls = stub([[200, overview], [200, post], [204, null]])
    const router = makeRouter()
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    wrapper.unmount()
    await flushPromises()

    expect(calls[2]).toMatchObject({ method: 'DELETE', url: '/api/studio/posts/p1' })
  })

  it('disables Generate when no format is chosen, and says so for a listing that is not approved', async () => {
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    stub([[200, overview], [200, post]])
    const router = makeRouter()
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test=new-check-instagram_post]').setValue(false)
    expect(wrapper.find('[data-test=new-generate]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('[data-test=new-no-caption]').exists()).toBe(true)

    stub([[200, overview]])
    await router.push('/studio/social/new/other')
    const missing = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(missing.find('[data-test=new-not-found]').exists()).toBe(true)
  })

  it('shows a tab for each chosen format with its own text', async () => {
    stub([[200, { ...post, formats: ['instagram_post', 'instagram_story', 'facebook_post'], storyEn: 'Badaro\n$210,000', facebookEn: 'A longer Facebook text' }]])
    const written: string[] = []
    vi.stubGlobal('navigator', { clipboard: { writeText: (text: string) => { written.push(text); return Promise.resolve() } } })
    const router = makeRouter()
    await router.push('/studio/social/p1?formats=instagram_story,facebook_post')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-format-instagram_post]').exists()).toBe(false)
    expect(wrapper.find('[data-test=post-story-preview]').text()).toContain('$210,000')

    await wrapper.find('[data-test=post-format-facebook_post]').trigger('click')
    expect(wrapper.find('[data-test=post-caption]').text()).toBe('A longer Facebook text')
    await wrapper.find('[data-test=post-copy]').trigger('click')
    await flushPromises()
    expect(written).toEqual(['A longer Facebook text'])
  })

  it('shows the Arabic caption on its tab and copies the caption in view', async () => {
    stub([[200, post]])
    const written: string[] = []
    vi.stubGlobal('navigator', { clipboard: { writeText: (text: string) => { written.push(text); return Promise.resolve() } } })
    const router = makeRouter()
    await router.push('/studio/recent/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    await wrapper.find('[data-test=post-lang-ar]').trigger('click')
    await wrapper.find('[data-test=post-copy]').trigger('click')
    await flushPromises()

    expect(written).toEqual(['غرفتا نوم في بدارو #بدارو'])
  })

  it('explains when the captions could not be written and leaves the boxes to fill in', async () => {
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    stub([[200, overview], [200, { ...post, captionEn: null, captionAr: null, writerFailed: true, writerError: 'budget_exceeded', writerDetail: 'Example provider diagnostic' }]])
    const router = makeRouter()
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=new-writer-failed]').text()).toContain('allowance')
    expect(wrapper.find('[data-test=new-writer-detail]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Example provider diagnostic')
    expect((wrapper.find('[data-test=new-text-instagram_post-en]').element as HTMLTextAreaElement).value).toBe('')
  })

  it('has no manual Share button, and downloads every photo for posting by hand', async () => {
    saveAs.mockClear()
    stub([[200, post]])
    const router = makeRouter()
    await router.push('/studio/recent/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-share]').exists()).toBe(false)
    expect(wrapper.find('[data-test=post-copy]').exists()).toBe(true)
    await wrapper.find('[data-test=post-download]').trigger('click')
    await flushPromises()

    expect(saveAs.mock.calls.map((c) => (c as unknown[])[1])).toEqual(['baytreel-instagram-post-1.jpg', 'baytreel-instagram-post-2.jpg'])
    expect(renderCover.mock.calls.map((c) => (c as unknown[])[3])).toMatchObject([{ plain: false }, { plain: true }])
  })

  it('lists the posts made with platform and language, and deletes one after asking', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [],
      posts: [{ id: 'p1', draftId: 'd1', listingId: null, title: 'Flat', status: 'ready', cover: null, createdAt: '2026-12-10T10:00:00Z', formats: ['instagram_post', 'instagram_story'], languages: ['en', 'ar'], publications: [{platform: 'instagram', status: 'published'}] }],
    }
    const calls = stub([[200, overview], [204, null]])
    const router = makeRouter()
    await router.push('/studio/recent')
    const wrapper = mount(StudioRecentPostsView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-p1]').text()).toContain('Flat')
    expect(wrapper.find('[data-test=post-p1]').text()).toContain('Instagram · English · العربية')
    expect(wrapper.find('[data-test=recent-publication-state]').text()).toContain('Published')
    expect(wrapper.find('[data-test=confirm-dialog]').exists()).toBe(false)
    await wrapper.find('[data-test=post-delete-p1]').trigger('click')
    expect(wrapper.find('[data-test=confirm-dialog]').text()).toContain('Delete this post?')
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()

    expect(calls[1]).toMatchObject({ method: 'DELETE', url: '/api/studio/posts/p1' })
    expect(wrapper.find('[data-test=post-p1]').exists()).toBe(false)
  })

  it('has no delete button on the post screen and offers explicit caption generation on the options page', async () => {
    stub([[200, post]])
    const router = makeRouter()
    await router.push('/studio/recent/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test=post-delete]').exists()).toBe(false)
    expect(wrapper.find('[data-test=post-copy]').attributes('aria-label')).toBe('Copy caption')

    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    stub([[200, overview], [200, post]])
    await router.push('/studio/social/new/d1')
    const options = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(options.find('[data-test=new-again]').text()).toContain('Regenerate captions')
  })
})
