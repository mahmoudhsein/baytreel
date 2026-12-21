import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import AssistantSettingsView from '../AssistantSettingsView.vue'

type Call = { url: string; method: string; body: string | null }

function serve(zernio: object, extra: (call: Call) => Response | null = () => null) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      const url = String(input)
      const call = { url, method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? init.body : null }
      calls.push(call)
      const custom = extra(call)
      if (custom) return Promise.resolve(custom)
      const body = url.endsWith('/zernio/status')
        ? zernio
        : url.includes('/whatsapp/status')
          ? { connected: false }
          : url.includes('/team')
            ? []
            : { greeting: null, areaRules: [], roundRobin: false }
      return Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }))
    }),
  )
  return calls
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const mountIt = () => mount(AssistantSettingsView, { global: { plugins: [i18n] } })

describe('Agency connects its own WhatsApp', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    window.history.replaceState({}, '', '/assistant/settings')
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows Connect WhatsApp when not connected and the server can start it', async () => {
    serve({ connected: false, phoneNumber: null, canConnect: true })
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test="wa-connect"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="wa-disconnect"]').exists()).toBe(false)
  })

  it('has no Connect button when the server cannot start it', async () => {
    serve({ connected: false, phoneNumber: null, canConnect: false })
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test="wa-connect"]').exists()).toBe(false)
  })

  it('asks the API for the Zernio page and sends the person there', async () => {
    const assign = vi.fn<(url: string) => void>()
    vi.stubGlobal('location', { ...window.location, assign, origin: 'https://app.example.com', pathname: '/assistant/settings', search: '' })
    const calls = serve({ connected: false, phoneNumber: null, canConnect: true }, (c) =>
      c.url.endsWith('/connect-link') ? json({ authUrl: 'https://zernio.example/connect' }) : null,
    )
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test="wa-connect"]').trigger('click')
    await flushPromises()
    const post = calls.find((c) => c.url === '/api/assistant/zernio/connect-link')!
    expect(JSON.parse(post.body!)).toEqual({ redirectUrl: 'https://app.example.com/assistant/settings' })
    expect(assign).toHaveBeenCalledWith('https://zernio.example/connect')
  })

  it('saves what Zernio returned and shows the number, with no account id typed', async () => {
    window.history.replaceState({}, '', '/assistant/settings?zernioState=SEALED&connected=whatsapp&accountId=acc1&username=%2B96181056225')
    const calls = serve({ connected: true, phoneNumber: '+96181056225', canConnect: true }, (c) =>
      c.url === '/api/assistant/zernio/connect' ? json({ connected: true, phoneNumber: '+96181056225', canConnect: true }) : null,
    )
    const wrapper = mountIt()
    await flushPromises()
    const post = calls.find((c) => c.url === '/api/assistant/zernio/connect')!
    expect(JSON.parse(post.body!)).toEqual({ state: 'SEALED', zernioAccountId: 'acc1', phoneNumber: '+96181056225' })
    expect(wrapper.find('[data-test="wa-status"]').text()).toContain('WhatsApp connected')
    expect(wrapper.find('[data-test="wa-phone"]').text()).toBe('+96181056225')
    expect(window.location.search).toBe('')
  })

  it('shows why the connection could not be saved', async () => {
    window.history.replaceState({}, '', '/assistant/settings?zernioState=OLD&connected=whatsapp&accountId=acc1')
    serve({ connected: false, phoneNumber: null, canConnect: true }, (c) =>
      c.url === '/api/assistant/zernio/connect' ? json({ status: 400, errorCode: 'zernio_connect_expired' }, 400) : null,
    )
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test="wa-connect-error"]').text()).toBe(i18n.global.t('errors.zernio_connect_expired'))
  })

  it('shows an error when Zernio sends the person back with a failure', async () => {
    window.history.replaceState({}, '', '/assistant/settings?zernioState=S&error=access_denied&platform=whatsapp')
    serve({ connected: false, phoneNumber: null, canConnect: true })
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test="wa-connect-error"]').text()).toBe(i18n.global.t('errors.zernio_connect_failed'))
  })

  it('disconnects', async () => {
    let connected = true
    const calls = serve({}, (c) => {
      if (c.method === 'DELETE') {
        connected = false
        return new Response(null, { status: 204 })
      }
      return c.url.endsWith('/zernio/status') ? json({ connected, phoneNumber: connected ? '+96181056225' : null, canConnect: true }) : null
    })
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test="wa-disconnect"]').trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.method === 'DELETE' && c.url === '/api/assistant/zernio')).toBe(true)
    expect(wrapper.find('[data-test="wa-status"]').text()).toContain('WhatsApp not connected')
    expect(wrapper.find('[data-test="wa-connect"]').exists()).toBe(true)
  })
})
