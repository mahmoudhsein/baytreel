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

describe('Assistant Today box', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows the counts and narrows the list to the leads due today', async () => {
    respond({
      counts: { new: 2, waiting: 0, closed: 0 },
      today: { due: 1, stale: 0, mine: 1 },
      items: [
        { ...lead('a', 'new', 'Nadine'), due: true, mine: true, ownerName: 'Rita', followUpOn: '2026-12-12' },
        { ...lead('b', 'new', 'Karim'), due: false, mine: false },
      ],
    })
    const wrapper = mount(AssistantLeadsView, { global: { plugins: [i18n, router] } })
    await flushPromises()
    expect(wrapper.find('[data-test="leads-today-due"]').text()).toContain('1')
    expect(wrapper.find('[data-test="lead-a"]').text()).toContain('Rita')
    await wrapper.find('[data-test="leads-today-due"]').trigger('click')
    expect(wrapper.find('[data-test="lead-a"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="lead-b"]').exists()).toBe(false)
  })
})
