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

  it('signs in with email and password and returns to the page asked for', async () => {
    const fetch = vi.fn<typeof globalThis.fetch>().mockResolvedValueOnce(session(person))
    vi.stubGlobal('fetch', fetch)
    const { wrapper, router } = await mountAt('/sign-in?redirect=/admin')

    await wrapper.find('[data-test=email]').setValue(' Rana@Agency.com ')
    await wrapper.find('[data-test=password]').setValue('correct horse battery')
    await wrapper.find('[data-test=sign-in]').trigger('submit')
    await flushPromises()

    expect(fetch.mock.calls[0]![0]).toBe('/api/auth/sign-in')
    expect(JSON.parse(String(fetch.mock.calls[0]![1]!.body))).toEqual({
      email: 'Rana@Agency.com',
      password: 'correct horse battery',
    })
    expect(useAuthStore().currentAgency?.id).toBe('a1')
    expect(router.currentRoute.value.fullPath).toBe('/admin')
  })

  it('says a wrong password plainly, and asks for both fields first', async () => {
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValue(json(400, { errorCode: 'invalid_credentials' }))
    vi.stubGlobal('fetch', fetch)
    const { wrapper } = await mountAt('/sign-in')

    await wrapper.find('[data-test=sign-in]').trigger('submit')
    expect(fetch).not.toHaveBeenCalled()
    expect(wrapper.findAll('.error-text')).toHaveLength(2)

    await wrapper.find('[data-test=email]').setValue('rana@agency.com')
    await wrapper.find('[data-test=password]').setValue('wrong one')
    await wrapper.find('[data-test=sign-in]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test=error]').text()).toBe('The email or password is not correct.')
    expect((wrapper.find('[data-test=password]').element as HTMLInputElement).value).toBe('')
  })

  it('creates an account with the agency code from the link, and sends several agencies to choose', async () => {
    const fetch = vi.fn<typeof globalThis.fetch>().mockResolvedValueOnce(
      session({
        ...person,
        agencies: [
          { id: 'a1', name: 'Demo Realty', slug: 'demo', role: 'staff' },
          { id: 'a2', name: 'Example Homes', slug: 'example', role: 'staff' },
        ],
      }),
    )
    vi.stubGlobal('fetch', fetch)
    const { wrapper, router } = await mountAt('/sign-in?code=CEDA-7K4Q9M&redirect=/admin')

    expect(wrapper.find('[data-test=sign-up]').exists()).toBe(true)
    expect((wrapper.find('[data-test=agency-code]').element as HTMLInputElement).value).toBe(
      'CEDA-7K4Q9M',
    )
    await wrapper.find('[data-test=name]').setValue(' Rana ')
    await wrapper.find('[data-test=new-email]').setValue('rana@agency.com')
    await wrapper.find('[data-test=new-password]').setValue('correct horse battery')
    await wrapper.find('[data-test=sign-up]').trigger('submit')
    await flushPromises()

    expect(fetch.mock.calls[0]![0]).toBe('/api/auth/sign-up')
    expect(JSON.parse(String(fetch.mock.calls[0]![1]!.body))).toEqual({
      agencyCode: 'CEDA-7K4Q9M',
      name: 'Rana',
      email: 'rana@agency.com',
      password: 'correct horse battery',
      language: 'en',
    })
    expect(router.currentRoute.value.fullPath).toBe('/choose-agency?redirect=/admin')
  })

  it('tells someone joining when the agency is full, in their own words', async () => {
    vi.stubGlobal(
      'fetch',
      vi
        .fn<typeof globalThis.fetch>()
        .mockResolvedValueOnce(json(409, { errorCode: 'user_limit_reached' }))
        .mockResolvedValueOnce(json(400, { errors: { password: ['too_short'] } })),
    )
    const { wrapper } = await mountAt('/sign-in')
    await wrapper.find('[data-test=to-sign-up]').trigger('click')

    await wrapper.find('[data-test=agency-code]').setValue('CEDA-7K4Q9M')
    await wrapper.find('[data-test=name]').setValue('Rana')
    await wrapper.find('[data-test=new-email]').setValue('rana@agency.com')
    await wrapper.find('[data-test=new-password]').setValue('correct horse battery')
    await wrapper.find('[data-test=sign-up]').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-test=error]').text()).toContain('used all its places')

    await wrapper.find('[data-test=sign-up]').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('Too short.')
  })

  it('lets BaytReel staff sign in with an emailed code', async () => {
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValueOnce(
        json(200, { email: 'rami@baytreel.com', resendAfterSeconds: 60, expiresInSeconds: 300 }),
      )
      .mockResolvedValueOnce(session({ ...person, isPlatformAdmin: true, agencies: [] }))
    vi.stubGlobal('fetch', fetch)
    const { wrapper, router } = await mountAt('/sign-in?redirect=/admin')

    await wrapper.find('[data-test=to-staff]').trigger('click')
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

  it('keeps email and password left to right in Arabic too', async () => {
    i18n.global.locale.value = 'ar'
    const { wrapper } = await mountAt('/sign-in')
    const input = wrapper.find('[data-test=email]')

    expect(input.attributes('type')).toBe('email')
    expect(input.attributes('autocomplete')).toBe('username')
    expect(input.attributes('dir')).toBe('ltr')
    expect(wrapper.find('[data-test=password]').attributes('dir')).toBe('ltr')
    expect(wrapper.text()).toContain('بريد العمل')
    i18n.global.locale.value = 'en'
  })
})
