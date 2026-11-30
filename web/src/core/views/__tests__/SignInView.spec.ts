import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { useAuthStore } from '@/core/stores/auth'
import SignInView from '../SignInView.vue'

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
      { path: '/sign-in', component: SignInView },
    ],
  })
  await router.push(path)
  const wrapper = mount(SignInView, { global: { plugins: [i18n, router] } })
  return { wrapper, router }
}

describe('SignInView', () => {
  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
  })

  afterEach(() => vi.unstubAllGlobals())

  it('sends a code, signs in with it and returns to the page asked for', async () => {
    const me = {
      id: 'u1',
      phoneNumber: '+9613123456',
      name: null,
      language: 'en',
      isPlatformAdmin: true,
      agencies: [],
    }
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValueOnce(
        json(200, { phoneNumber: '+9613123456', resendAfterSeconds: 60, expiresInSeconds: 300 }),
      )
      .mockResolvedValueOnce(
        json(200, { accessToken: 't', expiresAt: new Date(Date.now() + 60_000).toISOString(), me }),
      )
    vi.stubGlobal('fetch', fetch)
    const { wrapper, router } = await mountAt('/sign-in?redirect=/admin')

    await wrapper.find('[data-test=phone]').setValue('03 123 456')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('+9613123456')

    await wrapper.find('[data-test=code]').setValue('123456')
    await flushPromises()

    expect(JSON.parse(String(fetch.mock.calls[1]![1]!.body))).toEqual({
      phoneNumber: '+9613123456',
      code: '123456',
    })
    expect(useAuthStore().isPlatformAdmin).toBe(true)
    expect(router.currentRoute.value.fullPath).toBe('/admin')
  })

  it('shows the field error the API returns for a bad number', async () => {
    vi.stubGlobal(
      'fetch',
      vi
        .fn<typeof fetch>()
        .mockResolvedValue(json(400, { errors: { phoneNumber: ['invalid_phone'] } })),
    )
    const { wrapper } = await mountAt('/sign-in')

    await wrapper.find('[data-test=phone]').setValue('12')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.text()).toContain('Enter a valid phone number.')
  })
})
