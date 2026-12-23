import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import AssistantLeadsView from '../AssistantLeadsView.vue'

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
    { path: '/assistant/leads', name: 'assistant-leads', component: page },
    { path: '/assistant/leads/new', name: 'assistant-lead-new', component: page },
    { path: '/assistant/leads/:id', name: 'assistant-lead', component: page },
  ],
})

const lead = (id: string, status: string, name: string | null) => ({
  id,
  number: 1,
  name,
  channel: 'whatsapp',
  status,
  lastMessage: 'badde chi 3 bedroom',
  lastActivityAt: '2026-12-12T10:00:00Z',
})

describe('Assistant leads', () => {
  beforeEach(async () => {
    await router.push('/assistant/leads')
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows open leads and hides closed ones until filtered', async () => {
    respond({
      counts: { new: 1, waiting: 0, closed: 1 },
      items: [lead('a', 'new', 'Nadine'), lead('b', 'closed', null)],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test="lead-a"]').text()).toContain('Nadine')
    expect(wrapper.find('[data-test="lead-b"]').exists()).toBe(false)
    await wrapper.find('[data-test="leads-filter-closed"]').trigger('click')
    expect(wrapper.find('[data-test="lead-b"]').text()).toContain('Lead 1')
  })

  it('opens on the New chip, searches within it, and shows all open leads when it is switched off', async () => {
    respond({
      counts: { new: 1, waiting: 1, closed: 0 },
      items: [lead('a', 'new', 'Nadine'), lead('b', 'waiting', 'Omar')],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test="leads-filter-new"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.find('[data-test="lead-a"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="lead-b"]').exists()).toBe(false)
    await wrapper.find('[data-test="leads-search"]').setValue('omar')
    expect(wrapper.find('[data-test="lead-b"]').exists()).toBe(false)
    await wrapper.find('[data-test="leads-filter-new"]').trigger('click')
    expect(wrapper.find('[data-test="lead-b"]').exists()).toBe(true)
  })

  it('marks a lead that needs an agent as unassigned', async () => {
    respond({
      counts: { new: 1, waiting: 0, closed: 0 },
      items: [{ ...lead('a', 'waiting', 'Nadine'), needsAgent: true }, lead('b', 'new', 'Omar')],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test="leads-filter-new"]').trigger('click')
    expect(wrapper.find('[data-test="lead-a"]').text()).toContain('Unassigned')
    expect(wrapper.find('[data-test="lead-b"]').text()).not.toContain('Unassigned')
  })

  it('says so when there are no leads', async () => {
    respond({ counts: { new: 0, waiting: 0, closed: 0 }, items: [] })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test="leads-empty"]').exists()).toBe(true)
  })
})

describe('Assistant add lead errors', () => {
  beforeEach(async () => {
    await router.push('/assistant/leads')
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  const empty = { counts: { new: 0, waiting: 0, closed: 0 }, items: [] }

  async function openForm() {
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test="leads-new"]').trigger('click')
    await flushPromises()
    return wrapper
  }

  it('opens the form at its own address and Cancel goes back to the list', async () => {
    respond(empty)
    const wrapper = await openForm()
    expect(router.currentRoute.value.name).toBe('assistant-lead-new')
    expect(wrapper.find('[data-test="lead-form"]').exists()).toBe(true)
    await wrapper.find('[data-test="lead-cancel"]').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.name).toBe('assistant-leads')
    expect(wrapper.find('[data-test="lead-form"]').exists()).toBe(false)
  })

  it('refuses a malformed phone before calling the API and says why next to the field', async () => {
    respond(empty)
    const wrapper = await openForm()
    const calls = vi.mocked(fetch).mock.calls.length
    await wrapper.find('#lead-phone').setValue('abc')
    await wrapper.find('[data-test="lead-form"]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test="lead-phone-error"]').text()).toBe(
      'Enter a valid phone number.',
    )
    expect(vi.mocked(fetch).mock.calls.length).toBe(calls)
  })

  it('refuses an empty lead before calling the API and says why', async () => {
    respond(empty)
    const wrapper = await openForm()
    const calls = vi.mocked(fetch).mock.calls.length
    await wrapper.find('[data-test="lead-form"]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test="lead-phone-error"]').text()).toBe(
      'Add a name, a phone number or a first message.',
    )
    expect(vi.mocked(fetch).mock.calls.length).toBe(calls)
  })

  it('shows the API phone error next to the field', async () => {
    respond(empty)
    const wrapper = await openForm()
    respond({ status: 400, errors: { phone: ['invalid_phone'] } }, 400)
    await wrapper.find('#lead-phone').setValue('+961 99')
    await wrapper.find('#lead-phone').setValue('1234567')
    await wrapper.find('[data-test="lead-form"]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test="lead-phone-error"]').text()).toBe(
      'Enter a valid phone number.',
    )
  })

  it('shows a message in the form for any other API failure', async () => {
    respond(empty)
    const wrapper = await openForm()
    respond({}, 500)
    await wrapper.find('#lead-name').setValue('Nadine')
    await wrapper.find('[data-test="lead-form"]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test="lead-form-error"]').exists()).toBe(true)
  })
})

describe('Assistant Today box', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows the status counts and the owner, with no Mine, Due or Overdue chips', async () => {
    respond({
      counts: { new: 2, waiting: 0, closed: 0 },
      items: [
        { ...lead('a', 'new', 'Nadine'), ownerName: 'Rita', followUpOn: '2026-12-12' },
        { ...lead('b', 'new', 'Karim') },
      ],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test="leads-filter-new"]').text()).toContain('2')
    expect(wrapper.find('[data-test="lead-a"]').text()).toContain('Rita')
    expect(wrapper.find('[data-test="leads-today"]').exists()).toBe(false)
  })
})

describe('Assistant call leads', () => {
  beforeEach(async () => {
    await router.push('/assistant/leads')
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('adds a lead as a phone call, with no channel field', async () => {
    respond({ counts: { new: 0, waiting: 0, closed: 0 }, items: [] })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test="leads-new"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('#lead-channel').exists()).toBe(false)
    const created = {
      id: 'x',
      number: 1,
      name: null,
      phone: null,
      channel: 'call',
      status: 'new',
      note: null,
      messages: [],
      search: {
        state: 'none',
        error: null,
        wants: null,
        matches: [],
        draft: { text: null, error: null },
      },
      createdAt: '2026-12-12T10:00:00Z',
      lastActivityAt: '2026-12-12T10:00:00Z',
    }
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input) => {
        const url = String(input)
        const data = url.includes('/team') ? [] : url.includes('/agency') ? { agents: [] } : created
        return Promise.resolve(
          new Response(JSON.stringify(data), {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        )
      }),
    )
    await wrapper.find('#lead-phone').setValue('03123456')
    await wrapper.find('[data-test="lead-message"]').setValue('2 bedroom in Achrafieh')
    await wrapper.find('[data-test="lead-form"]').trigger('submit')
    await flushPromises()
    const [, init] = vi.mocked(fetch).mock.calls[0]!
    expect(JSON.parse(String(init?.body)).channel).toBe('call')
  })

  it('calls an unfinished call lead Open, not New', async () => {
    respond({
      counts: { new: 1, waiting: 0, closed: 0 },
      items: [{ ...lead('a', 'new', 'Nadine'), channel: 'call' }],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test="lead-a"] .badge').text()).toBe('Open')
  })
})

describe('Assistant conversations layout', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('searches the list by name or message', async () => {
    await router.push('/assistant/leads')
    respond({
      counts: { new: 2, waiting: 0, closed: 0 },
      items: [
        lead('a', 'new', 'Nadine'),
        { ...lead('b', 'new', 'Omar'), lastMessage: 'ابحث عن شقة في الحمرا' },
      ],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test="leads-search"]').setValue('omar')
    expect(wrapper.find('[data-test="lead-a"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="lead-b"]').exists()).toBe(true)
  })

  it('searches the list by phone, REF and area', async () => {
    await router.push('/assistant/leads')
    respond({
      counts: { new: 2, waiting: 0, closed: 0 },
      items: [
        {
          ...lead('a', 'new', 'Nadine'),
          phone: '+96103123456',
          refs: ['AB-1021'],
          areas: ['Hamra'],
        },
        {
          ...lead('b', 'new', 'Omar'),
          phone: '+96171999888',
          refs: ['CD-7'],
          areas: ['Achrafieh'],
        },
      ],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    const search = wrapper.find('[data-test="leads-search"]')
    for (const [typed, shown] of [
      ['ab-1021', 'a'],
      ['achraf', 'b'],
      ['+961 71-999 888', 'b'],
      ['0096103123456', 'a'],
      ['71 999', 'b'],
    ] as const) {
      await search.setValue(typed)
      expect(wrapper.find(`[data-test="lead-${shown}"]`).exists()).toBe(true)
      expect(
        wrapper
          .findAll('[data-test^="lead-"]')
          .filter((e) => /^lead-[ab]$/.test(e.attributes('data-test') ?? '')).length,
      ).toBe(1)
    }
  })

  it('opens the chosen lead beside the list', async () => {
    await router.push('/assistant/leads/a')
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input) => {
        const url = String(input)
        const body = url.endsWith('/leads')
          ? { counts: { new: 1, waiting: 0, closed: 0 }, items: [lead('a', 'new', 'Nadine')] }
          : url.includes('/team')
            ? []
            : url.includes('/agency')
              ? { agents: [] }
              : {
                  id: 'a',
                  number: 1,
                  name: 'Nadine',
                  phone: '+9613555111',
                  channel: 'whatsapp',
                  status: 'new',
                  note: null,
                  messages: [
                    {
                      id: 'm1',
                      side: 'lead',
                      text: 'badde chi 3 bedroom',
                      createdAt: '2026-12-12T10:00:00Z',
                    },
                  ],
                  search: {
                    state: 'done',
                    error: null,
                    wants: {
                      dealType: 'rent',
                      category: 'Apartment',
                      area: 'Hamra',
                      maxPrice: 1500,
                      bedrooms: 3,
                    },
                    matches: [],
                    draft: { text: null, error: null },
                  },
                  createdAt: '2026-12-12T10:00:00Z',
                  lastActivityAt: '2026-12-12T10:00:00Z',
                }
        return Promise.resolve(
          new Response(JSON.stringify(body), {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        )
      }),
    )
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test="lead-title"]').text()).toBe('Nadine')
    expect(wrapper.find('[data-test="search-wants"]').text()).toContain('Hamra')
    expect(wrapper.find('[data-test="assign-agent"]').exists()).toBe(false)
  })
})
