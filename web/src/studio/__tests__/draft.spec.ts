import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import type { Draft } from '@/api/studio'
import StudioDraftView from '../StudioDraftView.vue'
import StudioNewNoteView from '../StudioNewNoteView.vue'

const page = { template: '<div />' }

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/studio', name: 'studio-drafts', component: page },
      { path: '/studio/social', name: 'studio-social', component: page },
      { path: '/studio/social/new/:draftId', name: 'studio-post-new', component: page },
      { path: '/studio/new', name: 'studio-new', component: StudioNewNoteView },
      { path: '/studio/drafts/:id', name: 'studio-draft', component: StudioDraftView },
    ],
  })
}

const draft: Draft = {
  id: 'd1',
  source: 'note',
  senderEmail: null,
  note: 'badaro 2 bed 130m 4th floor, 210k',
  status: 'to_review',
  title: '2-bedroom apartment for sale in Badaro',
  titleAr: null,
  dealType: 'sale',
  category: 'Apartment',
  location: 'Badaro',
  priceAmount: 210000,
  attributes: { bedrooms: 2, size_sqm: 130, floor: 4 },
  descriptionEn: 'A 2-bedroom apartment.',
  descriptionAr: null,
  missing: [],
  writerFailed: false,
  writerError: null,
  writerDetail: null,
  transcript: null,
  voiceNote: null,
  photos: [],
  createdAt: '2026-12-10T10:00:00Z',
  decidedAt: null,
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
      const [status, body] = queue.shift() ?? [200, draft]
      return Promise.resolve(
        new Response(JSON.stringify(body), {
          status,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
    }),
  )
  return calls
}

async function open(id = 'd1') {
  const router = makeRouter()
  await router.push(`/studio/drafts/${id}`)
  const wrapper = mount(StudioDraftView, { global: { plugins: [i18n, router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('Studio draft review', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows the note beside the draft and creates the listing after saving the edits, with checks beside the fields', async () => {
    const calls = stub([
      [200, draft],
      [200, { ...draft, priceAmount: 205000 }],
      [
        200,
        {
          draft: { ...draft, priceAmount: 205000, status: 'ready' },
          warnings: [
            { checkCode: 'missing_field', kind: 'confirmed', field: 'attributes.bathrooms', currentValue: null, suggestedValue: null, params: {} },
          ],
          duplicates: [{ listingId: 'l9', ref: 'CD143282', title: 'Flat in Badaro' }],
        },
      ],
    ])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-note]').text()).toContain('badaro 2 bed')
    expect((wrapper.find('[data-test=f-price]').element as HTMLInputElement).value).toBe('210000')
    expect(wrapper.find('[data-test=draft-missing]').exists()).toBe(false)
    expect(wrapper.find('[data-test=draft-approve]').exists()).toBe(false)

    await wrapper.find('[data-test=f-price]').setValue('205000')
    await wrapper.find('[data-test=draft-form]').trigger('submit')
    await flushPromises()

    const put = calls.find((c) => c.method === 'PUT')!
    expect(put.body).toMatchObject({ priceAmount: 205000, dealType: 'sale', location: 'Badaro' })
    expect((put.body as { attributes: Record<string, number> }).attributes).toEqual({
      bedrooms: 2,
      size_sqm: 130,
      floor: 4,
    })
    expect(calls[calls.length - 1]!.url).toContain('/create-listing')
    // A warning sits next to its field; a possible duplicate is listed with a link; nothing blocked.
    expect(wrapper.find('[data-test=warn-bathrooms]').exists()).toBe(true)
    expect(wrapper.find('[data-test=draft-duplicate]').text()).toContain('CD143282')
    expect(wrapper.find('[data-test=draft-listing-text]').exists()).toBe(false)
    expect(wrapper.find('[data-test=draft-photo-post-hint]').text()).toContain('Add at least one photo')
    expect(wrapper.find('[data-test=draft-photo-post-hint]').classes()).toContain('warning-text')
  })

  it('refuses Save while a required fact is empty and marks those fields', async () => {
    const calls = stub([[200, { ...draft, dealType: null, priceAmount: null, missing: ['deal_type', 'price_amount'] }]])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-missing]').text()).toContain('sale or rent, price')
    await wrapper.find('[data-test=draft-form]').trigger('submit')
    await flushPromises()
    expect(wrapper.findAll('.error-text').length).toBe(2)
    expect(calls.some((c) => c.method === 'POST')).toBe(false)
  })

  it('tells staff when the note could not be read and leaves the form to fill in', async () => {
    stub([[200, { ...draft, writerFailed: true, writerDetail: 'Example provider diagnostic', title: null, dealType: null, category: null, location: null, priceAmount: null, attributes: {}, missing: ['deal_type'] }]])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-writer-failed]').exists()).toBe(true)
    expect(wrapper.find('[data-test=draft-form]').exists()).toBe(true)
    expect(wrapper.find('[data-test=draft-writer-detail]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Example provider diagnostic')
  })

  it('waits while the note is being written', async () => {
    stub([[200, { ...draft, status: 'writing', title: null }]])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-writing]').exists()).toBe(true)
    expect(wrapper.find('[data-test=draft-form]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('has no Create listing or Reject button; Save is enough', async () => {
    stub([[200, draft]])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-create]').exists()).toBe(false)
    expect(wrapper.find('[data-test=draft-reject]').exists()).toBe(false)
    expect(wrapper.find('[data-test=draft-save]').exists()).toBe(true)
  })
})

describe('Studio draft photos', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('lets staff correct a ready draft and remove its photos, without reject', async () => {
    stub([
      [
        200,
        {
          ...draft,
          status: 'ready',
          photos: [{ id: 'p1', status: 'ready', url: 'https://files.example/p1.jpg' }],
        },
      ],
    ])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-save]').attributes('disabled')).toBeUndefined()
    expect(wrapper.find('[data-test=draft-photo-remove]').exists()).toBe(true)
    expect(wrapper.find('[data-test=draft-reject]').exists()).toBe(false)
  })

  it('shows the photos and removes one', async () => {
    const calls = stub([
      [
        200,
        {
          ...draft,
          photos: [
            { id: 'p1', status: 'ready', url: 'https://files.example/p1.jpg' },
            { id: 'p2', status: 'ready', url: 'https://files.example/p2.jpg' },
          ],
        },
      ],
      [200, {}],
    ])
    const router = makeRouter()
    await router.push('/studio/drafts/d1')
    const wrapper = mount(StudioDraftView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    const items = wrapper.findAll('[data-test=draft-photos] li')
    expect(items).toHaveLength(2)
    expect(items[0]!.find('img').attributes('src')).toBe('https://files.example/p1.jpg')
    expect(items[1]!.find('img').attributes('src')).toBe('https://files.example/p2.jpg')

    await items[0]!.find('[data-test=draft-photo-remove]').trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.method === 'DELETE' && c.url.endsWith('/api/studio/photos/p1'))).toBe(true)
    expect(wrapper.findAll('[data-test=draft-photos] li')).toHaveLength(1)
    wrapper.unmount()
  })
})

describe('Studio voice notes', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('shows the transcript beside the recording on the draft', async () => {
    stub([
      [
        200,
        {
          ...draft,
          note: '',
          transcript: 'badaro two bedrooms',
          voiceNote: { id: 'v1', url: 'https://files.example/v1.webm' },
        },
      ],
    ])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-audio]').attributes('src')).toBe('https://files.example/v1.webm')
    expect(wrapper.find('[data-test=draft-transcript]').text()).toBe('badaro two bedrooms')
    expect(wrapper.find('[data-test=draft-note]').exists()).toBe(false)
  })

  it('explains when voice notes are not switched on and leaves the form to fill in', async () => {
    stub([[200, { ...draft, writerFailed: true, writerError: 'speech_not_configured', dealType: null, missing: ['deal_type'] }]])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-writer-failed]').text()).toContain("aren't switched on")
    expect(wrapper.find('[data-test=draft-form]').exists()).toBe(true)
  })
})

describe('Studio held emails', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  const held: Draft = { ...draft, source: 'email', senderEmail: 'broker@other.com', status: 'held' }

  it('shows who a held email came from and hides the form until staff decide', async () => {
    stub([[200, held]])
    const { wrapper } = await open()

    expect(wrapper.find('[data-test=draft-held]').text()).toContain('broker@other.com')
    expect(wrapper.find('[data-test=draft-form]').exists()).toBe(false)
  })

  it('releases a held email so it gets written', async () => {
    const calls = stub([
      [200, held],
      [200, { ...held, status: 'writing' }],
      [200, { ...draft, status: 'writing' }],
    ])
    const { wrapper } = await open()

    await wrapper.find('[data-test=draft-release]').trigger('click')
    await flushPromises()

    expect(calls[1]).toMatchObject({ method: 'POST', url: '/api/studio/drafts/d1/release' })
    expect(wrapper.find('[data-test=draft-writing]').exists()).toBe(true)
  })

  it('discards a held email and goes back to the list', async () => {
    const calls = stub([
      [200, held],
      [200, { ...held, status: 'rejected' }],
    ])
    const { wrapper, router } = await open()

    await wrapper.find('[data-test=draft-discard]').trigger('click')
    await flushPromises()

    expect(calls[1]).toMatchObject({ method: 'POST', url: '/api/studio/drafts/d1/reject' })
    expect(router.currentRoute.value.name).toBe('studio-drafts')
  })
})

describe('Studio new note', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('creates a draft from the note and opens it', async () => {
    const calls = stub([[200, { ...draft, status: 'writing' }]])
    const router = makeRouter()
    await router.push('/studio/new')
    const wrapper = mount(StudioNewNoteView, { global: { plugins: [i18n, router] } })

    expect(wrapper.find('[data-test=note-photo-post-hint]').text()).toContain('Add at least one photo')
    expect(wrapper.find('[data-test=note-photo-post-hint]').classes()).toContain('warning-text')
    await wrapper.find('[data-test=note-input]').setValue('villa beit mery 3 floors')
    await wrapper.find('[data-test=note-form]').trigger('submit')
    await flushPromises()

    expect(calls[0]).toMatchObject({ method: 'POST', body: { note: 'villa beit mery 3 floors' } })
    // The suggested listing opens on the same page.
    expect(router.currentRoute.value.name).toBe('studio-new')
    expect(wrapper.find('[data-test=note-suggestion]').exists()).toBe(true)
  })

  it('collapses the note to a strip after Create and lets the agent edit it', async () => {
    const calls = stub([
      [200, { ...draft, status: 'writing' }],
      [200, { ...draft, status: 'writing' }],
      [200, { ...draft, status: 'writing' }],
      [200, { ...draft, status: 'rejected' }],
    ])
    const router = makeRouter()
    await router.push('/studio/new')
    const wrapper = mount(StudioNewNoteView, { global: { plugins: [i18n, router] } })
    await wrapper.find('[data-test=note-input]').setValue('villa beit mery')
    await wrapper.find('[data-test=note-form]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test=note-form]').exists()).toBe(false)
    expect(wrapper.find('[data-test=note-strip]').text()).toContain('villa beit mery')

    await wrapper.find('[data-test=note-edit]').trigger('click')
    await flushPromises()
    expect((wrapper.find('[data-test=note-input]').element as HTMLTextAreaElement).value).toBe('villa beit mery')
    await wrapper.find('[data-test=note-form]').trigger('submit')
    await flushPromises()
    expect(calls.some((c) => c.url.endsWith('/api/studio/drafts/d1/reject'))).toBe(true)
  })

  it('uploads chosen photos straight away and sends their ids with the note', async () => {
    URL.createObjectURL = vi.fn<() => string>(() => 'blob:x')
    URL.revokeObjectURL = vi.fn<() => void>()
    const calls = stub([
      [200, { id: 'p1', uploadUrl: 'https://files.example/put', contentType: 'image/jpeg' }],
      [200, {}],
      [200, { id: 'p1', status: 'ready', url: 'https://files.example/p1.jpg' }],
      [200, { ...draft, status: 'writing' }],
    ])
    const router = makeRouter()
    await router.push('/studio/new')
    const wrapper = mount(StudioNewNoteView, { global: { plugins: [i18n, router] } })

    const input = wrapper.find('[data-test=note-photo-input]')
    const file = new File([new Uint8Array([0xff, 0xd8, 0xff])], 'a.jpg', { type: 'image/jpeg' })
    Object.defineProperty(input.element, 'files', { value: [file], configurable: true })
    await input.trigger('change')
    await flushPromises()

    expect(calls.map((c) => c.method + ' ' + c.url)).toEqual([
      'POST /api/studio/photos',
      'PUT https://files.example/put',
      'POST /api/studio/photos/p1/complete',
    ])
    expect(calls[0]!.body).toEqual({ contentType: 'image/jpeg', sizeBytes: 3 })
    expect(wrapper.find('[data-test=note-photo-post-hint]').exists()).toBe(false)

    await wrapper.find('[data-test=note-input]').setValue('villa beit mery')
    await wrapper.find('[data-test=note-form]').trigger('submit')
    await flushPromises()
    expect(calls[3]!.body).toEqual({ note: 'villa beit mery', photoIds: ['p1'] })
  })

  it('shows the field error when the note is empty', async () => {
    stub([[400, { status: 400, errors: { note: ['required'] } }]])
    const router = makeRouter()
    await router.push('/studio/new')
    const wrapper = mount(StudioNewNoteView, { global: { plugins: [i18n, router] } })

    await wrapper.find('[data-test=note-form]').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=note-error]').text()).toBe('Required.')
  })

  it('has one note box with record and add-photos beside it, and no separate voice section', async () => {
    stub([])
    const router = makeRouter()
    await router.push('/studio/new')
    const wrapper = mount(StudioNewNoteView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test=note-photo-add]').exists()).toBe(true)
    expect(wrapper.find('[data-test=note-voice]').exists()).toBe(false)
    expect(wrapper.find('[data-test=voice-input]').exists()).toBe(false)
  })
})
