import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { useAuthStore } from '@/core/stores/auth'
import type { Me } from '@/api/auth'
import App from '../App.vue'

const page = { template: '<p>page</p>' }

async function mountApp(me: Me | null, path = '/') {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: page, meta: { titleKey: 'nav.today' } },
      { path: '/sign-in', name: 'sign-in', component: page, meta: { bare: true } },
      { path: '/more', name: 'more', component: page },
      { path: '/listings', name: 'listings', component: page },
      {
        path: '/fix/review',
        name: 'fix-queue',
        component: page,
        meta: { requiresAgency: true },
      },
      {
        path: '/fix/exports',
        name: 'fix-exports',
        component: page,
        meta: { requiresAgency: true },
      },
      { path: '/studio', name: 'studio-drafts', component: page, meta: { requiresAgency: true } },
      {
        path: '/studio/social',
        name: 'studio-social',
        component: page,
        meta: { requiresAgency: true },
      },
      {
        path: '/studio/recent',
        name: 'studio-recent',
        component: page,
        meta: { requiresAgency: true },
      },
      {
        path: '/settings/profile',
        name: 'settings-profile',
        component: page,
        meta: { section: 'settings' },
      },
      {
        path: '/admin/agencies',
        name: 'admin-agencies',
        component: page,
        meta: { titleKey: 'admin.tabs.agencies' },
      },
      {
        path: '/admin/sources',
        name: 'admin-sources',
        component: page,
        meta: { titleKey: 'admin.tabs.sources' },
      },
      {
        path: '/admin/jobs',
        name: 'admin-jobs',
        component: page,
        meta: { titleKey: 'admin.tabs.jobs' },
      },
      {
        path: '/admin/ai-usage',
        name: 'admin-ai-usage',
        component: page,
        meta: { titleKey: 'admin.tabs.aiUsage' },
      },
    ],
  })
  const auth = useAuthStore()
  if (me) {
    auth.signIn({ accessToken: 't', expiresAt: new Date(Date.now() + 60_000).toISOString(), me })
  }
  await router.push(path)
  return mount(App, { global: { plugins: [i18n, router] } })
}

const agent: Me = {
  id: 'u1',
  email: 'person@agency.com',
  name: 'Rana Khoury',
  language: 'en',
  isPlatformAdmin: false,
  agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' }],
}

describe('App shell', () => {
  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
  })

  afterEach(() => vi.unstubAllGlobals())

  it('shows no app chrome while signed out', async () => {
    const wrapper = await mountApp(null, '/sign-in')

    expect(wrapper.find('.tabbar').exists()).toBe(false)
    expect(wrapper.text()).toContain('page')
  })

  it('gives agency staff their agency, the page title and no Admin entry', async () => {
    const wrapper = await mountApp(agent)

    expect(wrapper.find('[data-test=page-title]').text()).toBe('Today')
    expect(wrapper.find('[data-test=agency]').text()).toContain('Demo Realty')
    expect(wrapper.find('[data-test=nav-admin-agencies]').exists()).toBe(false)
    expect(wrapper.find('[data-test=ai-provider-alerts]').exists()).toBe(false)
    expect(wrapper.findAll('.tabbar a').map((a) => a.text())).toEqual(['Today', 'Listings', 'More'])
  })

  it('puts the agency pages inside the agency box, Today above it', async () => {
    const wrapper = await mountApp(agent)
    const box = wrapper.find('[data-test=agency]')

    expect(box.findAll('a').map((a) => a.text())).toEqual(['Listings', 'Settings'])
    expect(box.find('[data-test=nav-home]').exists()).toBe(false)
    expect(wrapper.find('[data-test=nav-home]').exists()).toBe(true)
  })

  it('links agency settings in the sidebar and keeps More lit on a phone', async () => {
    const wrapper = await mountApp(agent, '/settings/profile')

    expect(wrapper.find('[data-test=nav-settings-profile]').classes()).toContain('on')
    expect(wrapper.find('.tabbar a.on').text()).toBe('More')
  })

  it('shows Review only to an agency that has BaytReel Fix', async () => {
    const products = vi.fn<typeof fetch>(() =>
      Promise.resolve(
        new Response(
          JSON.stringify({
            id: 'a1',
            name: 'Demo Realty',
            slug: 'demo',
            role: 'staff',
            products: ['fix'],
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        ),
      ),
    )
    vi.stubGlobal('fetch', products)
    const wrapper = await mountApp(agent)
    await flushPromises()

    expect(products.mock.calls[0]![0]).toBe('/api/agency')
    expect(wrapper.findAll('.tabbar a').map((a) => a.text())).toEqual([
      'Today',
      'Listings',
      'Review',
      'More',
    ])
  })

  it("names the agency in the reader's language when its profile has that name", async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>(() =>
        Promise.resolve(
          new Response(
            JSON.stringify({
              id: 'a1',
              name: 'Demo Realty',
              slug: 'demo',
              role: 'staff',
              products: [],
              displayNameEn: 'Demo Realty',
              displayNameAr: 'ديمو للعقارات',
            }),
            { status: 200, headers: { 'Content-Type': 'application/json' } },
          ),
        ),
      ),
    )
    const wrapper = await mountApp(agent)
    await flushPromises()
    expect(wrapper.find('[data-test=agency-name]').text()).toBe('Demo Realty')
    i18n.global.locale.value = 'ar'
    await flushPromises()
    expect(wrapper.find('[data-test=agency-name]').text()).toBe('ديمو للعقارات')
    i18n.global.locale.value = 'en'
  })

  it('adds one side-menu item per admin section for BaytReel staff', async () => {
    const fetcher = vi.fn<typeof fetch>(() =>
      Promise.resolve(
        new Response(JSON.stringify([{
          provider: 'anthropic', errorCode: 'provider_billing', rejected: 2, lastRejectedAt: '2026-12-30T08:00:00Z',
          lastSuccessfulAt: null,
        }]), { status: 200, headers: { 'Content-Type': 'application/json' } }),
      ),
    )
    vi.stubGlobal('fetch', fetcher)
    const wrapper = await mountApp(
      { ...agent, isPlatformAdmin: true, agencies: [] },
      '/admin/sources',
    )

    expect(wrapper.find('[data-test=nav-admin-sources]').classes()).toContain('on')
    expect(wrapper.find('[data-test=nav-admin-agencies]').classes()).not.toContain('on')
    expect(wrapper.find('[data-test=page-title]').text()).toBe('Sources')
    expect(
      wrapper
        .find('.staff')
        .findAll('a')
        .map((a) => a.text()),
    ).toEqual(['Agencies', 'Sources', 'Jobs', 'Usage'])
    expect(wrapper.find('[data-test=nav-settings-profile]').exists()).toBe(false)
    expect(wrapper.findAll('.tabbar a').map((a) => a.text())).toEqual(['Today', 'More'])
    await flushPromises()
    expect(fetcher.mock.calls.some(([url]) => url === '/api/admin/ai-provider-alerts')).toBe(true)
    expect(wrapper.get('[data-test=ai-provider-alerts]').text()).toContain('Anthropic')
    expect(wrapper.get('[data-test=ai-provider-alerts]').text()).toContain('2 billing-related AI failures')
    wrapper.unmount()
  })

  it('leaves an agency page for the first admin section when staff end their last support view', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>(() => Promise.resolve(new Response(null, { status: 204 }))),
    )
    const staff: Me = {
      ...agent,
      isPlatformAdmin: true,
      agencies: [],
      impersonations: [
        {
          id: 'i1',
          agencyId: 'a9',
          agencyName: 'Test Confidence',
          reason: 'Checking the first sync',
          startedAt: '2026-12-03T10:00:00Z',
          expiresAt: '2026-12-03T11:00:00Z',
        },
      ],
    }
    const wrapper = await mountApp(staff, '/fix/review')
    expect(wrapper.find('[data-test=agency]').text()).toContain('Test Confidence')

    await wrapper.find('[data-test=end-support-view-a9]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=page-title]').text()).toBe('Agencies')
    expect(wrapper.find('[data-test=agency]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('collapses the side menu to icons and remembers it', async () => {
    const wrapper = await mountApp(agent)

    await wrapper.find('[data-test=collapse]').trigger('click')

    expect(wrapper.find('.app').classes()).toContain('collapsed')
    expect(wrapper.find('[data-test=nav-home]').attributes('title')).toBe('Today')
    expect(localStorage.getItem('baytreel.sideCollapsed')).toBe('1')
  })

  it('groups Listings, Review and Exports under BaytReel Fix, with the counts,, opened when a child page shows', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((url) =>
        Promise.resolve(
          new Response(
            JSON.stringify(
              String(url) === '/api/fix/overview'
                ? {
                    totals: { openChanges: 372 },
                    progress: { approved: 100, edited: 8, exported: 40 },
                  }
                : {
                    id: 'a1',
                    name: 'Demo Realty',
                    slug: 'demo',
                    role: 'staff',
                    products: ['fix'],
                  },
            ),
            { status: 200, headers: { 'Content-Type': 'application/json' } },
          ),
        ),
      ),
    )
    const wrapper = await mountApp(agent)
    await flushPromises()
    const head = wrapper.find('[data-test=nav-fix]')

    expect(head.text()).toBe('BaytReel Fix')
    expect(head.attributes('aria-expanded')).toBe('false')
    expect(wrapper.find('#nav-group-fix-items').attributes('style')).toContain('display: none')

    await flushPromises()
    await head.trigger('click')
    expect(head.attributes('aria-expanded')).toBe('true')
    expect(wrapper.findAll('#nav-group-fix-items a').map((a) => a.text())).toEqual([
      'Listings',
      'Review372',
      'Exports68',
    ])
    expect(wrapper.find('[data-test=nav-settings-profile]').exists()).toBe(true)
  })

  it('opens BaytReel Fix by itself on one of its pages', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>(() =>
        Promise.resolve(
          new Response(
            JSON.stringify({
              id: 'a1',
              name: 'Demo Realty',
              slug: 'demo',
              role: 'staff',
              products: ['fix'],
            }),
            { status: 200, headers: { 'Content-Type': 'application/json' } },
          ),
        ),
      ),
    )
    const wrapper = await mountApp(agent, '/fix/review')
    await flushPromises()

    expect(wrapper.find('[data-test=nav-fix]').attributes('aria-expanded')).toBe('true')
    expect(wrapper.find('[data-test=nav-fix-queue]').classes()).toContain('on')
  })
  it('groups Drafts and Social under BaytReel Studio and opens it on its page', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input) =>
        Promise.resolve(
          new Response(
            String(input).includes('/api/studio/')
              ? JSON.stringify({
                  inboxAddress: null,
                  counts: { toReview: 0, held: 0, approved: 0, exported: 0 },
                  items: [],
                })
              : JSON.stringify({
                  id: 'a1',
                  name: 'Demo Realty',
                  slug: 'demo',
                  role: 'staff',
                  products: ['fix', 'studio'],
                }),
            { status: 200, headers: { 'Content-Type': 'application/json' } },
          ),
        ),
      ),
    )
    const wrapper = await mountApp(agent, '/studio')
    await flushPromises()

    expect(wrapper.find('[data-test=nav-studio]').text()).toBe('BaytReel Studio')
    expect(wrapper.find('[data-test=nav-studio]').attributes('aria-expanded')).toBe('true')
    expect(wrapper.findAll('#nav-group-studio-items a').map((a) => a.text())).toEqual([
      'Drafts',
      'Social',
      'Recent posts',
    ])
    expect(wrapper.find('[data-test=nav-studio-drafts]').classes()).toContain('on')
    // Fix stays closed: nothing of it is showing.
    expect(wrapper.find('[data-test=nav-fix]').attributes('aria-expanded')).toBe('false')
  })
})
