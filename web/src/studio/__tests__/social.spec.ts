import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import type { Post, PostsOverview } from '@/api/studio'
import StudioPostView from '../StudioPostView.vue'
import StudioSocialView from '../StudioSocialView.vue'

const page = { template: '<div />' }

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/studio', name: 'studio-drafts', component: page },
      { path: '/studio/social', name: 'studio-social', component: StudioSocialView },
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
        new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }),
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

  it('lists approved listings and makes a post for the one chosen', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: '2-bedroom apartment in Badaro', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    const calls = stub([[200, overview], [200, { ...post, status: 'writing' }], [200, { ...post, status: 'writing' }]])
    const router = makeRouter()
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=social-listings]').text()).toContain('2-bedroom apartment in Badaro')
    await wrapper.find('[data-test=social-make-d1]').trigger('click')
    await flushPromises()

    expect(calls[1]).toMatchObject({ method: 'POST', url: '/api/studio/posts', body: { draftId: 'd1', formats: ['instagram_post'] } })
    expect(router.currentRoute.value.name).toBe('studio-post')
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
  })

  it('lets staff choose formats before generating', async () => {
    setActivePinia(createPinia())
    const overview: PostsOverview = {
      listings: [{ id: 'd1', title: 'Flat', cover: null, approvedAt: '2026-12-10T10:00:00Z' }],
      posts: [],
    }
    const calls = stub([[200, overview], [200, { ...post, status: 'writing' }], [200, { ...post, status: 'writing' }]])
    const router = makeRouter()
    await router.push('/studio/social')
    const wrapper = mount(StudioSocialView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    await wrapper.find('[data-test=social-format-instagram_story]').setValue(true)
    await wrapper.find('[data-test=social-format-facebook_post]').setValue(true)
    await wrapper.find('[data-test=social-format-instagram_post]').setValue(false)
    await wrapper.find('[data-test=social-make-d1]').trigger('click')
    await flushPromises()

    expect(calls[1]).toMatchObject({ body: { draftId: 'd1', formats: ['instagram_story', 'facebook_post'] } })

    await wrapper.find('[data-test=social-format-instagram_story]').setValue(false)
    await wrapper.find('[data-test=social-format-facebook_post]').setValue(false)
    expect(wrapper.find('[data-test=social-make-d1]').attributes('disabled')).toBeDefined()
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
    expect(wrapper.find('[data-test=post-size]').text()).toContain('1080 × 1920')

    await wrapper.find('[data-test=post-format-facebook_post]').trigger('click')
    expect((wrapper.find('[data-test=post-text-facebook_post-en]').element as HTMLTextAreaElement).value).toBe('A longer Facebook text')
    expect(wrapper.find('[data-test=post-size]').text()).toContain('1200 × 630')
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
})
