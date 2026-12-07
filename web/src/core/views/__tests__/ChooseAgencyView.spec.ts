import { beforeEach, describe, expect, it } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { useAuthStore } from '@/core/stores/auth'
import ChooseAgencyView from '../ChooseAgencyView.vue'

const future = new Date(Date.now() + 3_600_000).toISOString()
const me = {
  id: 'u1',
  email: 'rana@agency.example',
  name: 'Rana Khoury',
  language: 'en',
  isPlatformAdmin: false,
  agencies: [
    { id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'manager' as const },
    { id: 'a2', name: 'Example Homes', slug: 'example', role: 'agent' as const },
  ],
}

describe('Choose agency', () => {
  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })

  it('asks members of several agencies to choose, then works in the one chosen', async () => {
    const auth = useAuthStore()
    auth.signIn({ accessToken: 't', expiresAt: future, me })
    expect(auth.needsAgencyChoice).toBe(true)
    expect(auth.currentAgency?.id).toBe('a1')

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', name: 'home', component: { template: '<p />' } },
        { path: '/listings', name: 'listings', component: { template: '<p />' } },
        { path: '/admin', name: 'admin', component: { template: '<p />' } },
        { path: '/choose-agency', name: 'choose-agency', component: ChooseAgencyView },
      ],
    })
    await router.push('/choose-agency?redirect=/listings')
    const wrapper = mount(ChooseAgencyView, { global: { plugins: [i18n, router] } })

    expect(wrapper.find('[data-test=agency-example]').text()).toContain('Agent')
    expect(wrapper.find('[data-test=admin]').exists()).toBe(false)
    await wrapper.find('[data-test=agency-example]').trigger('click')
    await flushPromises()

    expect(auth.currentAgency).toEqual({
      id: 'a2',
      name: 'Example Homes',
      role: 'agent',
      readOnly: false,
    })
    expect(auth.needsAgencyChoice).toBe(false)
    expect(router.currentRoute.value.fullPath).toBe('/listings')

    // The choice survives a reload.
    setActivePinia(createPinia())
    const again = useAuthStore()
    again.signIn({ accessToken: 't', expiresAt: future, me })
    expect(again.currentAgency?.id).toBe('a2')
  })

  it('shows their own agency instead of a support view once they choose it', () => {
    const auth = useAuthStore()
    auth.signIn({
      accessToken: 't',
      expiresAt: future,
      me: {
        ...me,
        isPlatformAdmin: true,
        impersonations: [
          {
            id: 'i1',
            agencyId: 'a9',
            agencyName: 'Other Realty',
            reason: 'Help',
            startedAt: future,
            expiresAt: future,
          },
        ],
      },
    })
    expect(auth.currentAgency?.readOnly).toBe(true)

    auth.selectAgency('a1')
    expect(auth.impersonation).toBeNull()
    expect(auth.currentAgency).toEqual({
      id: 'a1',
      name: 'Demo Realty',
      role: 'manager',
      readOnly: false,
    })

    auth.selectAgency('a9')
    expect(auth.currentAgency?.id).toBe('a9')
  })
})
