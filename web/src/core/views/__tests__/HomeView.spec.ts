import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'
import HomeView from '../HomeView.vue'

const page = { template: '<p>page</p>' }
const json = (body: unknown) =>
  Promise.resolve(
    new Response(JSON.stringify(body), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }),
  )

describe('Today', () => {
  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
  })
  afterEach(() => vi.unstubAllGlobals())

  it('greets by first name and lists what waits for the agency', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input) => {
        const url = String(input)
        if (url.startsWith('/api/listings'))
          return json({ items: [], total: 24, page: 1, pageSize: 25 })
        if (url === '/api/findings/summary')
          return json({
            listings: 9,
            counts: [
              { checkCode: 'missing_field', kind: 'confirmed', severity: 'missing', count: 12 },
              { checkCode: 'title_format', kind: 'likely', severity: 'polish', count: 5 },
            ],
          })
        if (url === '/api/fix/exports') return json({ waiting: 3, items: [] })
        return json({})
      }),
    )
    const auth = useAuthStore()
    auth.signIn({
      accessToken: 't',
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
      me: {
        id: 'u1',
        email: 'person@agency.com',
        name: 'Rana Khoury',
        language: 'en',
        isPlatformAdmin: false,
        agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' }],
      },
    })
    const agency = useAgencyStore()
    vi.spyOn(agency, 'has').mockImplementation((p) => p === 'fix')
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', name: 'home', component: page },
        { path: '/listings', name: 'listings', component: page },
        { path: '/fix/review', name: 'fix-queue', component: page },
        { path: '/fix/exports', name: 'fix-exports', component: page },
        { path: '/admin', name: 'admin', component: page },
      ],
    })
    const wrapper = mount(HomeView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('.greeting').text()).toMatch(/Good (morning|afternoon|evening), Rana$/)
    expect(wrapper.find('[data-test=task-review]').text()).toContain('17 findings to review')
    expect(wrapper.find('[data-test=task-review]').text()).toContain('On 9 listings')
    expect(wrapper.find('[data-test=task-export]').text()).toContain('3 approved fixes to export')
    expect(wrapper.find('[data-test=listings-card]').text()).toContain('24')
    // The agency is in the side menu already; it isn't repeated here.
    expect(wrapper.find('[data-test=agencies]').exists()).toBe(false)
  })

  it('shows leads needing attention, quick actions and recent activity', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input) => {
        const url = String(input)
        if (url.startsWith('/api/listings'))
          return json({ items: [], total: 4, page: 1, pageSize: 25 })
        if (url === '/api/findings/summary') return json({ listings: 0, counts: [] })
        if (url === '/api/assistant/leads')
          return json({
            counts: { new: 1, waiting: 0, closed: 0 },
            items: [
              {
                id: 'l1',
                number: 7,
                name: 'Nadine',
                channel: 'whatsapp',
                status: 'new',
                lastMessage: 'Is it still available?',
                lastActivityAt: '2026-12-19T10:00:00Z',
              },
            ],
          })
        return json({})
      }),
    )
    const auth = useAuthStore()
    auth.signIn({
      accessToken: 't',
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
      me: {
        id: 'u1',
        email: 'person@agency.com',
        name: 'Rana Khoury',
        language: 'en',
        isPlatformAdmin: false,
        agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' }],
      },
    })
    vi.spyOn(useAgencyStore(), 'has').mockImplementation((p) => p === 'assistant')
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', name: 'home', component: page },
        { path: '/listings', name: 'listings', component: page },
        { path: '/assistant', name: 'assistant-leads', component: page },
        { path: '/assistant/leads/:id', name: 'assistant-lead', component: page },
      ],
    })
    const wrapper = mount(HomeView, { global: { plugins: [i18n, router] } })
    await flushPromises()

    expect(wrapper.find('[data-test=lead-l1]').text()).toContain('Nadine')
    expect(wrapper.find('[data-test=action-add-lead]').exists()).toBe(true)
    expect(wrapper.find('[data-test=action-post]').exists()).toBe(false)
    expect(wrapper.find('[data-test=assistant-card]').text()).toContain('1')
    expect(wrapper.find('[data-test=activity]').text()).toContain('Lead: Nadine')
  })
})
