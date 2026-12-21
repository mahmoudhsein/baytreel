import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import ZernioConnection from '../admin/ZernioConnection.vue'

const disconnected = {
  connected: false,
  zernioAccountId: null,
  phoneNumber: null,
  apiConfigured: true,
  webhookConfigured: true,
  webhookUrl: 'https://api.example.com/api/assistant/zernio/webhook',
  lastInboundAt: null,
  lastWebhookAt: null,
  lastWebhookResult: null,
  lastSendAt: null,
  lastSendResult: null,
  lastPayloadShape: null,
  lastLead: null,
}
const connected = { ...disconnected, connected: true, zernioAccountId: 'acc123', phoneNumber: '+96181056225' }

type Call = { url: string; method: string; body: string | null }

function serve(handler: (call: Call) => Response) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      const call = { url: String(input), method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? init.body : null }
      calls.push(call)
      return Promise.resolve(handler(call))
    }),
  )
  return calls
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const mountIt = () => mount(ZernioConnection, { props: { agencyId: 'ag1' }, global: { plugins: [i18n] } })

describe('Admin Zernio connection', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    window.history.replaceState({}, '', '/')
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows the webhook address and what the server has', async () => {
    const calls = serve(() => json(disconnected))
    const wrapper = mountIt()
    await flushPromises()
    expect(calls[0]!.url).toBe('/api/admin/agencies/ag1/zernio')
    expect((wrapper.find('[data-test="zernio-url"]').element as HTMLInputElement).value).toContain('/zernio/webhook')
    expect(wrapper.find('[data-test="zernio-step-key"]').text()).toContain('✓')
    expect(wrapper.find('[data-test="zernio-step-saved"]').text()).toContain('○')
  })

  it('saves the account id and the number', async () => {
    const calls = serve((c) => json(c.method === 'PUT' ? connected : disconnected))
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test="zernio-account"]').setValue('acc123')
    await wrapper.find('[data-test="zernio-phone"]').setValue('+96181056225')
    await wrapper.find('#zernio-form').trigger('submit')
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT')!
    expect(JSON.parse(put.body!)).toEqual({ zernioAccountId: 'acc123', phoneNumber: '+96181056225' })
    expect(wrapper.find('[data-test="zernio-saved"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="zernio-step-saved"]').text()).toContain('✓')
  })

  it('shows a field error next to the account id', async () => {
    serve((c) => (c.method === 'PUT' ? json({ status: 400, errors: { zernioAccountId: ['required'] } }, 400) : json(disconnected)))
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('#zernio-form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain(i18n.global.t('validation.required'))
  })

  it('shows why the connect link failed', async () => {
    serve((c) =>
      c.url.endsWith('/connect-link') ? json({ status: 409, errorCode: 'zernio_not_configured' }, 409) : json(disconnected),
    )
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test="zernio-connect"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test="zernio-error"]').text()).toBe(i18n.global.t('errors.zernio_not_configured'))
  })

  it('saves the account Zernio returns after the connect page', async () => {
    window.history.replaceState({}, '', '/admin/agencies?zernioAgency=ag1&connected=whatsapp&accountId=acc999')
    const calls = serve((c) => json(c.method === 'PUT' ? { ...connected, zernioAccountId: 'acc999' } : disconnected))
    mountIt()
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT')!
    expect(JSON.parse(put.body!).zernioAccountId).toBe('acc999')
  })

  it('shows the last send failure and what became of the newest lead', async () => {
    serve(() =>
      json({
        ...connected,
        lastSendAt: '2026-12-21T18:00:00Z',
        lastSendResult: 'failed:400:template_required',
        lastLead: { at: '2026-12-21T17:59:00Z', searchState: 'done', searchError: null, reply: 'failed', replyError: 'rejected', why: 'handed_off:unsupported_message' },
      }),
    )
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('[data-test="zernio-last-send"]').text()).toContain('400 · template_required')
    expect(wrapper.find('[data-test="zernio-last-lead"]').text()).toContain('reply not sent')
    expect(wrapper.find('[data-test="zernio-lead-why"]').text()).toContain('handed_off:unsupported_message')
  })

  it('disconnects', async () => {
    const calls = serve((c) => (c.method === 'DELETE' ? new Response(null, { status: 204 }) : json(connected)))
    const wrapper = mountIt()
    await flushPromises()
    await wrapper.find('[data-test="zernio-disconnect"]').trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.method === 'DELETE' && c.url === '/api/admin/agencies/ag1/zernio')).toBe(true)
  })
})
