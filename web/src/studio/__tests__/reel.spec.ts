import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import type { Reel } from '@/api/studio'

const render = vi.hoisted(() => vi.fn<(frames: unknown, options: unknown) => Promise<Blob>>())
const supported = vi.hoisted(() => ({ value: true }))

vi.mock('../reel', () => ({
  ReelUnsupportedError: class ReelUnsupportedError extends Error {},
  ReelPhotosError: class ReelPhotosError extends Error {},
  canMakeReel: () => supported.value,
  renderReel: render,
}))

import StudioReelView from '../StudioReelView.vue'

const page = { template: '<div />' }

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/studio/social/:id', name: 'studio-post', component: page },
      { path: '/studio/social/:id/reel', name: 'studio-reel', component: StudioReelView },
    ],
  })
}

const reel: Reel = {
  totalSeconds: 8,
  frames: [
    { photoId: 'a', url: 'https://files.example/a.jpg', textEn: 'Apartment · Badaro', textAr: 'شقة في بدارو', seconds: 4 },
    { photoId: 'b', url: 'https://files.example/b.jpg', textEn: '$210,000', textAr: '210,000$', seconds: 4 },
  ],
}

function stub(body: unknown, status = 200) {
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>(() =>
      Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })),
    ),
  )
}

async function open() {
  const router = makeRouter()
  await router.push('/studio/social/p1/reel')
  const wrapper = mount(StudioReelView, { global: { plugins: [i18n, router] } })
  await flushPromises()
  return wrapper
}

describe('Studio reel', () => {
  beforeEach(() => {
    supported.value = true
    render.mockReset()
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:reel', revokeObjectURL: () => {} }))
  })
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('shows the planned frames and the total length', async () => {
    stub(reel)
    const wrapper = await open()

    expect(wrapper.findAll('[data-test=reel-frames] li')).toHaveLength(2)
    expect((wrapper.findAll('[data-test=reel-text]')[0]!.element as HTMLInputElement).value).toBe('Apartment · Badaro')
    expect(wrapper.text()).toContain('8 seconds in all')
  })

  it('makes the video from the edited frames in the chosen language and offers it to play', async () => {
    stub(reel)
    render.mockResolvedValue(new Blob(['x'], { type: 'video/mp4' }))
    const wrapper = await open()

    await wrapper.findAll('[data-test=reel-text]')[0]!.setValue('Bright apartment')
    await wrapper.findAll('[data-test=reel-down]')[0]!.trigger('click')
    await wrapper.find('[data-test=reel-make]').trigger('click')
    await flushPromises()

    const [frames, options] = render.mock.calls[0]!
    expect(frames).toEqual([
      { url: 'https://files.example/b.jpg', text: '$210,000', seconds: 4 },
      { url: 'https://files.example/a.jpg', text: 'Bright apartment', seconds: 4 },
    ])
    expect(options).toMatchObject({ rtl: false })
    expect(wrapper.find('[data-test=reel-video]').attributes('src')).toBe('blob:reel')
    expect(wrapper.find('[data-test=reel-download]').exists()).toBe(true)
  })

  it('uses the Arabic words right to left when Arabic is chosen', async () => {
    stub(reel)
    render.mockResolvedValue(new Blob(['x']))
    const wrapper = await open()

    await wrapper.find('[data-test=reel-lang-ar]').trigger('click')
    await wrapper.find('[data-test=reel-make]').trigger('click')
    await flushPromises()

    const [frames, options] = render.mock.calls[0]!
    expect((frames as Array<{ text: string }>)[0]!.text).toBe('شقة في بدارو')
    expect(options).toMatchObject({ rtl: true })
  })

  it('keeps at least one frame and lets one be removed', async () => {
    stub(reel)
    const wrapper = await open()

    await wrapper.findAll('[data-test=reel-remove]')[0]!.trigger('click')
    expect(wrapper.findAll('[data-test=reel-frames] li')).toHaveLength(1)
    expect(wrapper.find('[data-test=reel-remove]').attributes('disabled')).toBeDefined()
  })

  it('says so when the browser cannot make video, and when the photos cannot be read', async () => {
    supported.value = false
    stub(reel)
    const wrapper = await open()
    expect(wrapper.find('[data-test=reel-unsupported]').exists()).toBe(true)
    expect(wrapper.find('[data-test=reel-make]').attributes('disabled')).toBeDefined()

    supported.value = true
    const { ReelPhotosError } = await import('../reel')
    render.mockRejectedValue(new ReelPhotosError('photo'))
    const again = await open()
    await again.find('[data-test=reel-make]').trigger('click')
    await flushPromises()
    expect(again.find('[data-test=reel-error]').text()).toContain("photos couldn't be loaded")
  })

  it('says so when the listing has no photos', async () => {
    stub({ frames: [], totalSeconds: 0 })
    const wrapper = await open()

    expect(wrapper.find('[data-test=reel-empty]').exists()).toBe(true)
  })
})
