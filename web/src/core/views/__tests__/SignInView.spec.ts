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
      { path: '/choose-agency', name: 'choose-agency', component: { template: '<p>choose</p>' } },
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
      email: 'rami@agency.com',
      name: null,
      language: 'en',
      isPlatformAdmin: true,
      agencies: [],
    }
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValueOnce(
        json(200, { email: 'rami@agency.com', resendAfterSeconds: 60, expiresInSeconds: 300 }),
      )
      .mockResolvedValueOnce(
        json(200, { accessToken: 't', expiresAt: new Date(Date.now() + 60_000).toISOString(), me }),
      )
    vi.stubGlobal('fetch', fetch)
    const { wrapper, router } = await mountAt('/sign-in?redirect=/admin')

    await wrapper.find('[data-test=email]').setValue(' Rami@Agency.com ')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(JSON.parse(String(fetch.mock.calls[0]![1]!.body))).toEqual({
      email: 'Rami@Agency.com',
      language: 'en',
    })
    expect(wrapper.text()).toContain('rami@agency.com')

    await wrapper.find('[data-test=code]').setValue('123456')
    await flushPromises()

    expect(JSON.parse(String(fetch.mock.calls[1]![1]!.body))).toEqual({
      email: 'rami@agency.com',
      code: '123456',
    })
    expect(useAuthStore().isPlatformAdmin).toBe(true)
    expect(router.currentRoute.value.fullPath).toBe('/admin')
  })

  it('sends members of several agencies to choose one, keeping where they were heading', async () => {
    const me = {
      id: 'u1',
      email: 'rami@agency.com',
      name: null,
      language: 'en',
      isPlatformAdmin: false,
      agencies: [
        { id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'manager' },
        { id: 'a2', name: 'Example Homes', slug: 'example', role: 'agent' },
      ],
    }
    vi.stubGlobal(
      'fetch',
      vi
        .fn<typeof globalThis.fetch>()
        .mockResolvedValueOnce(
          json(200, { email: 'rami@agency.com', resendAfterSeconds: 60, expiresInSeconds: 300 }),
        )
        .mockResolvedValueOnce(
          json(200, {
            accessToken: 't',
            expiresAt: new Date(Date.now() + 60_000).toISOString(),
            me,
          }),
        ),
    )
    const { wrapper, router } = await mountAt('/sign-in?redirect=/admin')

    await wrapper.find('[data-test=email]').setValue('rami@agency.com')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    await wrapper.find('[data-test=code]').setValue('123456')
    await flushPromises()

    expect(router.currentRoute.value.fullPath).toBe('/choose-agency?redirect=/admin')
  })

  it('shows the field error the API returns for a bad address', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>().mockResolvedValue(json(400, { errors: { email: ['invalid_email'] } })),
    )
    const { wrapper } = await mountAt('/sign-in')

    await wrapper.find('[data-test=email]').setValue('71 557 121')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.text()).toContain('Enter an email address such as name@agency.com.')
  })

  it('asks for an email with an email keyboard, left to right in Arabic too', async () => {
    i18n.global.locale.value = 'ar'
    const { wrapper } = await mountAt('/sign-in')
    const input = wrapper.find('[data-test=email]')

    expect(input.attributes('type')).toBe('email')
    expect(input.attributes('autocomplete')).toBe('email')
    expect(input.attributes('dir')).toBe('ltr')
    expect(wrapper.text()).toContain('البريد الإلكتروني للعمل')
    i18n.global.locale.value = 'en'
  })
})
