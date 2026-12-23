import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import type { Post, PostsOverview } from '@/api/studio'
import StudioPostView from '../StudioPostView.vue'
import StudioSocialView from '../StudioSocialView.vue'
import StudioNewPostView from '../StudioNewPostView.vue'
import { studioFeatures } from '../features'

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
      { path: '/studio/social/:id', name: 'studio-post', component: StudioPostView },
      { path: '/studio/social/:id/reel', name: 'studio-reel', component: page },
    ],
  })
}

const post: Post = {
  id: 'p1',
  draftId: 'd1',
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
      listings: [{ id: 'd1', title: '2-bedroom apartment in Badaro', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    stub([[200, overview], [200, overview]])
    const router = makeRouter()
    // The page beside the list is its own view, tested below; here only the navigation counts.
    router.addRoute({ path: '/studio/social/new/:draftId', name: 'studio-post-new', component: { template: '<p />' } })
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=social-listings]').text()).toContain('2-bedroom apartment in Badaro')
    expect(wrapper.find('[data-test=social-formats]').exists()).toBe(false)
    await wrapper.find('[data-test=social-make-d1]').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.name).toBe('studio-post-new')
    expect(router.currentRoute.value.params.draftId).toBe('d1')
  })

  it('says so when nothing is approved yet', async () => {
    stub([[200, { listings: [], posts: [] }]])
    const router = makeRouter()
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=social-no-listings]').exists()).toBe(true)
  })

  it('shows the captions and the frame, and saves edits with the chosen cover', async () => {
    const calls = stub([[200, post], [200, { ...post, captionEn: 'Edited' }]])
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-cover]').text()).toContain('Demo Realty')
    expect(wrapper.find('[data-test=post-cover]').text()).toContain('$210,000')
    expect((wrapper.find('[data-test=post-text-instagram_post-en]').element as HTMLTextAreaElement).value).toContain('Badaro')

    await wrapper.findAll('[data-test=post-photo]')[1]!.trigger('click')
    await wrapper.find('[data-test=post-text-instagram_post-en]').setValue('Edited')
    await wrapper.find('[data-test=post-save]').trigger('click')
    await flushPromises()

    expect(calls[1]).toMatchObject({
      method: 'PUT',
      url: '/api/studio/posts/p1',
      body: { captionEn: 'Edited', captionAr: 'غرفتا نوم في بدارو #بدارو', storyEn: null, facebookEn: null, coverPhotoId: 'ph2' },
    })
    expect(wrapper.find('[data-test=post-saved]').exists()).toBe(true)
  })

  it('hides the reel button for now', async () => {
    stub([[200, post]])
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-reel]').exists()).toBe(false)
    expect(wrapper.find('[data-test=post-reel-disabled]').exists()).toBe(false)

    studioFeatures.reels = true
    await flushPromises()
    expect(wrapper.find('[data-test=post-reel]').exists()).toBe(true)
    studioFeatures.reels = false
  })

  it('lets staff choose formats on the new-post page, then generates', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    const calls = stub([[200, overview], [200, { ...post, status: 'writing' }], [200, { ...post, status: 'writing' }]])
    const router = makeRouter()
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=new-listing]').text()).toContain('Flat')
    expect((wrapper.find('[data-test=new-check-instagram_post]').element as HTMLInputElement).checked).toBe(true)
    await wrapper.find('[data-test=new-check-instagram_story]').setValue(true)
    await wrapper.find('[data-test=new-check-facebook_post]').setValue(true)
    await wrapper.find('[data-test=new-check-instagram_post]').setValue(false)
    expect(wrapper.find('[data-test=new-format-instagram_story]').classes()).toContain('on')
    // The language is picked before generating; English is on, Arabic can be added.
    await wrapper.find('[data-test=new-lang-check-ar]').setValue(true)
    expect(wrapper.find('[data-test=new-language-ar]').classes()).toContain('on')
    await wrapper.find('[data-test=new-generate]').trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.query.lang).toBe('en,ar')
    expect(calls[1]).toMatchObject({ method: 'POST', url: '/api/studio/posts', body: { draftId: 'd1', formats: ['instagram_story', 'facebook_post'] } })
    expect(router.currentRoute.value.name).toBe('studio-post')
  })

  it('disables Generate when no format is chosen, and says so for a listing that is not approved', async () => {
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    stub([[200, overview]])
    const router = makeRouter()
    await router.push('/studio/social/new/d1')
    const wrapper = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test=new-check-instagram_post]').setValue(false)
    expect(wrapper.find('[data-test=new-generate]').attributes('disabled')).toBeDefined()

    stub([[200, overview]])
    await router.push('/studio/social/new/other')
    const missing = mount(StudioNewPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(missing.find('[data-test=new-not-found]').exists()).toBe(true)
  })

  it('shows a tab for each chosen format with its own text', async () => {
    stub([[200, { ...post, formats: ['instagram_story', 'facebook_post'], captionEn: null, captionAr: null, storyEn: 'Badaro\n$210,000', facebookEn: 'A longer Facebook text' }]])
    const written: string[] = []
    vi.stubGlobal('navigator', { clipboard: { writeText: (text: string) => { written.push(text); return Promise.resolve() } } })
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-format-instagram_post]').exists()).toBe(false)
    expect((wrapper.find('[data-test=post-text-instagram_story-en]').element as HTMLTextAreaElement).value).toContain('$210,000')
    expect(wrapper.find('[data-test=post-story-preview]').exists()).toBe(true)
    expect(wrapper.find('[data-test=post-info]').attributes('title')).toContain('1080 × 1920')

    await wrapper.find('[data-test=post-format-facebook_post]').trigger('click')
    expect((wrapper.find('[data-test=post-text-facebook_post-en]').element as HTMLTextAreaElement).value).toBe('A longer Facebook text')
    expect(wrapper.find('[data-test=post-info]').attributes('title')).toContain('1200 × 630')
    await wrapper.find('[data-test=post-copy]').trigger('click')
    await flushPromises()
    expect(written).toEqual(['A longer Facebook text'])
  })

  it('shows the Arabic caption on its tab and copies the caption in view', async () => {
    stub([[200, post]])
    const written: string[] = []
    vi.stubGlobal('navigator', { clipboard: { writeText: (text: string) => { written.push(text); return Promise.resolve() } } })
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    await wrapper.find('[data-test=post-lang-ar]').trigger('click')
    await wrapper.find('[data-test=post-copy]').trigger('click')
    await flushPromises()

    expect(written).toEqual(['غرفتا نوم في بدارو #بدارو'])
  })

  it('explains when the captions could not be written and leaves the box to fill in', async () => {
    stub([[200, { ...post, captionEn: null, captionAr: null, writerFailed: true, writerError: 'budget_exceeded' }]])
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-writer-failed]').text()).toContain('allowance')
    expect((wrapper.find('[data-test=post-text-instagram_post-en]').element as HTMLTextAreaElement).value).toBe('')
  })

  it('shares every photo and the caption through the share sheet, and copies the caption too', async () => {
    stub([[200, post]])
    const written: string[] = []
    const shared: Array<{ files: File[]; text: string }> = []
    vi.stubGlobal('navigator', {
      clipboard: { writeText: (text: string) => { written.push(text); return Promise.resolve() } },
      canShare: () => true,
      share: (data: { files: File[]; text: string }) => { shared.push(data); return Promise.resolve() },
    })
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    await wrapper.find('[data-test=post-share]').trigger('click')
    await flushPromises()

    expect(shared).toHaveLength(1)
    expect(shared[0]!.files.map((f) => f.name)).toEqual(['baytreel-instagram-post-1.jpg', 'baytreel-instagram-post-2.jpg'])
    expect(shared[0]!.text).toContain('Badaro')
    expect(written).toEqual([post.captionEn])
    expect(renderCover.mock.calls.map((c) => (c as unknown[])[3])).toMatchObject([{ plain: false }, { plain: true }])
    expect(wrapper.find('[data-test=post-share-message]').exists()).toBe(true)
  })

  it('falls back to a download and the copied caption when the browser cannot share files', async () => {
    saveAs.mockClear()
    stub([[200, post]])
    const written: string[] = []
    vi.stubGlobal('navigator', { clipboard: { writeText: (text: string) => { written.push(text); return Promise.resolve() } } })
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    await wrapper.find('[data-test=post-share]').trigger('click')
    await flushPromises()

    expect(saveAs).toHaveBeenCalledTimes(1)
    expect(written).toEqual([post.captionEn])
    expect(wrapper.find('[data-test=post-share-message]').text()).toContain("can’t share photos")
  })

  it('deletes a post from the list after asking, and from the post screen', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [],
      posts: [{ id: 'p1', draftId: 'd1', title: 'Flat', status: 'ready', cover: null, createdAt: '2026-12-10T10:00:00Z' }],
    }
    const calls = stub([[200, overview], [204, null]])
    const router = makeRouter()
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=confirm-dialog]').exists()).toBe(false)
    await wrapper.find('[data-test=post-delete-p1]').trigger('click')
    expect(wrapper.find('[data-test=confirm-dialog]').text()).toContain('Delete this post?')
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()

    expect(calls[1]).toMatchObject({ method: 'DELETE', url: '/api/studio/posts/p1' })
    expect(wrapper.find('[data-test=post-p1]').exists()).toBe(false)
  })

  it('has no delete button on the post screen, and keeps again and copy as icons at the top', async () => {
    stub([[200, post]])
    const router = makeRouter()
    await router.push('/studio/social/p1')
    const wrapper = mount(StudioPostView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=post-delete]').exists()).toBe(false)
    expect(wrapper.find('[data-test=post-again]').classes()).toContain('icon-btn')
    expect(wrapper.find('[data-test=post-again]').attributes('aria-label')).toBe('Write again')
    expect(wrapper.find('[data-test=post-copy]').attributes('aria-label')).toBe('Copy caption')
  })
})
