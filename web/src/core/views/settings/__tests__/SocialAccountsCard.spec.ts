import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import SocialAccountsCard from '../SocialAccountsCard.vue'

type Call = { url: string; method: string; body: string | null }
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const instagram = { id: 'a1', platform: 'instagram', name: 'Demo Realty', username: 'demo', needsReconnect: false, connectedAt: '2026-12-24T10:00:00Z' }
const facebook = { id: 'a2', platform: 'facebook', name: 'Demo Realty Page', username: null, needsReconnect: true, connectedAt: '2026-12-24T10:00:00Z' }

interface World {
  zernio?: object | null
  social?: { canConnect: boolean; accounts: object[] } | null
  extra?: (call: Call) => Response | null
}
/** Answers by address; a null product answers 404, as a switched-off product does. */
function serve({ zernio = { connected: false, phoneNumber: null, canConnect: true }, social = { canConnect: true, accounts: [] }, extra = () => null }: World = {}) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      const url = String(input)
      const call = { url, method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? init.body : null }
      calls.push(call)
      const custom = extra(call)
      if (custom) return Promise.resolve(custom)
      if (url.endsWith('/zernio/status')) return Promise.resolve(zernio ? json(zernio) : json({}, 404))
      if (url.includes('/whatsapp/status')) return Promise.resolve(json({ connected: false }))
      if (url.endsWith('/social/sync')) return Promise.resolve(social ? json(social) : json({}, 404))
      return Promise.resolve(json({}, 404))
    }),
  )
  return calls
}

const mountIt = () => mount(SocialAccountsCard, { global: { plugins: [i18n], stubs: { Teleport: true } } })

describe('Social accounts card', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    window.history.replaceState({}, '', '/settings/social')
  })
  afterEach(() => vi.unstubAllGlobals())

  it('lists WhatsApp, Instagram and Facebook with Connect for each that is not connected', async () => {
    serve()
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test=wa-connect]').exists()).toBe(true)
    expect(wrapper.find('[data-test=social-connect-instagram]').exists()).toBe(true)
    expect(wrapper.find('[data-test=social-connect-facebook]').exists()).toBe(true)
    expect(wrapper.find('[data-test=wa-disconnect]').exists()).toBe(false)
  })

  it('has no Connect button when the server cannot start a connection', async () => {
    serve({ zernio: { connected: false, phoneNumber: null, canConnect: false }, social: { canConnect: false, accounts: [] } })
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test=wa-connect]').exists()).toBe(false)
    expect(wrapper.find('[data-test=social-connect-instagram]').exists()).toBe(false)
  })

  it('hides the rows of a product that is switched off, without an error', async () => {
    serve({ zernio: null, social: null })
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test=social-whatsapp]').exists()).toBe(false)
    expect(wrapper.find('[data-test=social-instagram]').exists()).toBe(false)
    expect(wrapper.find('[data-test=social-error]').exists()).toBe(false)
  })

  it('sends the person to Zernio for WhatsApp and returns to the Social accounts page', async () => {
    const assign = vi.fn<(url: string) => void>()
    vi.stubGlobal('location', { ...window.location, assign, origin: 'https://app.example.com', pathname: '/settings/social', search: '' })
    const calls = serve({ extra: (c) => (c.url.endsWith('/zernio/connect-link') ? json({ authUrl: 'https://zernio.example/wa' }) : null) })
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test=wa-connect]').trigger('click')
    await flushPromises()
    expect(JSON.parse(calls.find((c) => c.url === '/api/assistant/zernio/connect-link')!.body!)).toEqual({ redirectUrl: 'https://app.example.com/settings/social' })
    expect(assign).toHaveBeenCalledWith('https://zernio.example/wa')
  })

  it('sends the person to Zernio for Instagram and returns to the Social accounts page', async () => {
    const assign = vi.fn<(url: string) => void>()
    vi.stubGlobal('location', { ...window.location, assign, origin: 'https://app.example.com', pathname: '/settings/social', search: '' })
    const calls = serve({ extra: (c) => (c.url.endsWith('/social/connect-link') ? json({ authUrl: 'https://zernio.example/ig' }) : null) })
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test=social-connect-instagram]').trigger('click')
    await flushPromises()
    expect(JSON.parse(calls.find((c) => c.url.endsWith('/social/connect-link'))!.body!)).toEqual({ platform: 'instagram', redirectUrl: 'https://app.example.com/settings/social' })
    expect(assign).toHaveBeenCalledWith('https://zernio.example/ig')
  })

  it('reads what was connected, marks a page that needs reconnecting, and disconnects after a confirmation', async () => {
    const calls = serve({
      zernio: { connected: true, phoneNumber: '+96181056225', canConnect: true },
      social: { canConnect: true, accounts: [instagram, facebook] },
      extra: (c) => (c.method === 'DELETE' && c.url.endsWith('/social/accounts/a1') ? new Response(null, { status: 204 }) : null),
    })
    const wrapper = mountIt()
    await flushPromises()
    expect(calls.some((c) => c.url.endsWith('/social/sync'))).toBe(true)
    expect(wrapper.find('[data-test=wa-phone]').text()).toBe('+96181056225')
    expect(wrapper.findAll('[data-test=social-account]')).toHaveLength(2)
    expect(wrapper.find('[data-test=social-needs-reconnect]').exists()).toBe(true)
    // One row per account; no "add another" button.
    expect(wrapper.findAll('li.row')).toHaveLength(3)
    expect(wrapper.find('[data-test=social-add-instagram]').exists()).toBe(false)
    await wrapper.findAll('[data-test=social-disconnect]')[0]!.trigger('click')
    expect(calls.some((c) => c.method === 'DELETE')).toBe(false)
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()
    expect(calls.find((c) => c.method === 'DELETE')?.url.endsWith('/api/studio/social/accounts/a1')).toBe(true)
  })

  it('saves what Zernio returned for WhatsApp and shows the number', async () => {
    window.history.replaceState({}, '', '/settings/social?zernioState=SEALED&connected=whatsapp&accountId=acc1&username=%2B96181056225')
    const calls = serve({
      zernio: { connected: true, phoneNumber: '+96181056225', canConnect: true },
      extra: (c) => (c.url === '/api/assistant/zernio/connect' ? json({ connected: true, phoneNumber: '+96181056225', canConnect: true }) : null),
    })
    const wrapper = mountIt()
    await flushPromises()
    expect(JSON.parse(calls.find((c) => c.url === '/api/assistant/zernio/connect')!.body!)).toEqual({ state: 'SEALED', zernioAccountId: 'acc1', phoneNumber: '+96181056225' })
    expect(wrapper.find('[data-test=wa-phone]').text()).toBe('+96181056225')
    expect(window.location.search).toBe('')
  })

  it('shows why a WhatsApp connection could not be saved, and a failed return from Zernio', async () => {
    window.history.replaceState({}, '', '/settings/social?zernioState=OLD&connected=whatsapp&accountId=acc1')
    serve({ extra: (c) => (c.url === '/api/assistant/zernio/connect' ? json({ status: 400, errorCode: 'zernio_connect_expired' }, 400) : null) })
    const expired = mountIt()
    await flushPromises()
    expect(expired.find('[data-test=social-error]').text()).toBe(i18n.global.t('errors.zernio_connect_expired'))

    window.history.replaceState({}, '', '/settings/social?zernioState=S&error=access_denied&platform=whatsapp')
    serve()
    const failed = mountIt()
    await flushPromises()
    expect(failed.find('[data-test=social-error]').text()).toBe(i18n.global.t('errors.zernio_connect_failed'))
  })

  it('disconnects WhatsApp after a confirmation', async () => {
    let connected = true
    const calls = serve({
      extra: (c) => {
        if (c.method === 'DELETE') {
          connected = false
          return new Response(null, { status: 204 })
        }
        return c.url.endsWith('/zernio/status') ? json({ connected, phoneNumber: connected ? '+96181056225' : null, canConnect: true }) : null
      },
    })
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test=wa-disconnect]').trigger('click')
    expect(calls.some((c) => c.method === 'DELETE')).toBe(false)
    await wrapper.find('[data-test=confirm-yes]').trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.method === 'DELETE' && c.url === '/api/assistant/zernio')).toBe(true)
    expect(wrapper.find('[data-test=wa-connect]').exists()).toBe(true)
  })

  it('shows a failed read instead of staying silent', async () => {
    serve({ extra: (c) => (c.url.endsWith('/social/sync') ? json({ errorCode: 'social_connect_failed' }, 502) : null) })
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test=social-error]').exists()).toBe(true)
  })
})
