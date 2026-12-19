import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { useAuthStore } from '@/core/stores/auth'
import StaffSignInView from '../StaffSignInView.vue'

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

async function mountAt(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { template: '<p>home</p>' } },
      { path: '/admin', component: { template: '<p>admin</p>' } },
      { path: '/staff-sign-in', component: StaffSignInView },
    ],
  })
  await router.push(path)
  const wrapper = mount(StaffSignInView, { global: { plugins: [i18n, router] } })
  return { wrapper, router }
}

describe('StaffSignInView', () => {
  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
  })

  afterEach(() => vi.unstubAllGlobals())

  const session = (me: Record<string, unknown>) =>
    json(200, { accessToken: 't', expiresAt: new Date(Date.now() + 60_000).toISOString(), me })
  const person = {
    id: 'u1',
    email: 'rana@agency.com',
    name: 'Rana',
    language: 'en',
    isPlatformAdmin: false,
    agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' }],
  }

  it('lets BaytReel staff sign in with an emailed code', async () => {
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValueOnce(
        json(200, { email: 'rami@baytreel.com', resendAfterSeconds: 60, expiresInSeconds: 300 }),
      )
      .mockResolvedValueOnce(session({ ...person, isPlatformAdmin: true, agencies: [] }))
    vi.stubGlobal('fetch', fetch)
    const { wrapper, router } = await mountAt('/staff-sign-in?redirect=/admin')

    await wrapper.find('[data-test=staff-email]').setValue('rami@baytreel.com')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('rami@baytreel.com')
    await wrapper.find('[data-test=code]').setValue('123456')
    await flushPromises()

    expect(JSON.parse(String(fetch.mock.calls[1]![1]!.body))).toEqual({
      email: 'rami@baytreel.com',
      code: '123456',
    })
    expect(useAuthStore().isPlatformAdmin).toBe(true)
    expect(router.currentRoute.value.fullPath).toBe('/admin')
  })
})
