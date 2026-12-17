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
        new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }),
      ),
    ),
  )
}

const page = { template: '<div />' }
const router = createRouter({
  history: createMemoryHistory(),
  routes: [
    { path: '/assistant', name: 'assistant-leads', component: page },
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
  beforeEach(() => {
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

  it('marks a lead that needs an agent as unassigned', async () => {
    respond({
      counts: { new: 1, waiting: 0, closed: 0 },
      items: [{ ...lead('a', 'waiting', 'Nadine'), needsAgent: true }, lead('b', 'new', 'Omar')],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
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
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  const empty = { counts: { new: 0, waiting: 0, closed: 0 }, items: [] }

  async function openForm() {
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test="leads-new"]').trigger('click')
    return wrapper
  }

  it('refuses a malformed phone before calling the API and says why next to the field', async () => {
    respond(empty)
    const wrapper = await openForm()
    const calls = vi.mocked(fetch).mock.calls.length
    await wrapper.find('#lead-phone').setValue('abc')
    await wrapper.find('[data-test="lead-form"]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test="lead-phone-error"]').text()).toBe('Enter a valid phone number.')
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
    expect(wrapper.find('[data-test="lead-phone-error"]').text()).toBe('Enter a valid phone number.')
  })

  it('shows a message in the form for any other API failure', async () => {
    respond(empty)
    const wrapper = await openForm()
    respond({}, 500)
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
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('adds a lead as a phone call, with no channel field', async () => {
    respond({ counts: { new: 0, waiting: 0, closed: 0 }, items: [] })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    await wrapper.find('[data-test="leads-new"]').trigger('click')
    expect(wrapper.find('#lead-channel').exists()).toBe(false)
    respond({ id: 'x' })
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
