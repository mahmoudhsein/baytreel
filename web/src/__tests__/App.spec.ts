import { beforeEach, describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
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
        path: '/settings/profile',
        name: 'settings-profile',
        component: page,
        meta: { section: 'settings' },
      },
      { path: '/admin', name: 'admin', component: page, meta: { titleKey: 'nav.admin' } },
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
  phoneNumber: '+96170000101',
  name: 'Rana Khoury',
  language: 'en',
  isPlatformAdmin: false,
  agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'manager' }],
}

describe('App shell', () => {
  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
  })

  it('shows no app chrome while signed out', async () => {
    const wrapper = await mountApp(null, '/sign-in')

    expect(wrapper.find('.tabbar').exists()).toBe(false)
    expect(wrapper.text()).toContain('page')
  })

  it('gives agency staff their agency, the page title and no Admin entry', async () => {
    const wrapper = await mountApp(agent)

    expect(wrapper.find('[data-test=page-title]').text()).toBe('Today')
    expect(wrapper.find('[data-test=agency]').text()).toContain('Demo Realty')
    expect(wrapper.find('[data-test=admin-link]').exists()).toBe(false)
    expect(wrapper.findAll('.tabbar a').map((a) => a.text())).toEqual(['Today', 'Listings', 'More'])
  })

  it('links agency settings in the sidebar and keeps More lit on a phone', async () => {
    const wrapper = await mountApp(agent, '/settings/profile')

    expect(wrapper.find('[data-test=nav-settings-profile]').classes()).toContain('on')
    expect(wrapper.find('.tabbar a.on').text()).toBe('More')
  })

  it('adds Admin for BaytReel staff', async () => {
    const wrapper = await mountApp({ ...agent, isPlatformAdmin: true, agencies: [] }, '/admin')

    expect(wrapper.find('[data-test=admin-link]').classes()).toContain('on')
    expect(wrapper.find('[data-test=nav-settings-profile]').exists()).toBe(false)
    expect(wrapper.findAll('.tabbar a').map((a) => a.text())).toEqual(['Today', 'Admin', 'More'])
  })
})
