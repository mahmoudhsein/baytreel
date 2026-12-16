import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import WhatsAppPanel from '../admin/WhatsAppPanel.vue'

const disconnected = {
  connected: false,
  phoneNumberId: null,
  businessAccountId: null,
  webhookUrl: null,
  verifyToken: null,
  webhookVerifiedAt: null,
  lastInboundAt: null,
  lastWebhookAt: null,
  lastWebhookResult: null,
}
const connected = {
  ...disconnected,
  connected: true,
  phoneNumberId: '123',
  webhookUrl: 'https://api.example.com/api/assistant/whatsapp/webhook/abc',
  verifyToken: 'verify-me',
}

function serve(status: unknown) {
  const calls: { url: string; method: string; body: string | null }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      calls.push({ url: String(input), method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? init.body : null })
      return Promise.resolve(new Response(JSON.stringify(status), { status: 200, headers: { 'Content-Type': 'application/json' } }))
    }),
  )
  return calls
}

const mountPanel = () =>
  mount(WhatsAppPanel, { props: { agencyId: 'ag1', agencyName: 'Acme' }, global: { plugins: [i18n] } })

describe('Admin WhatsApp panel', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('loads the agency connection from the admin API', async () => {
    const calls = serve(connected)
    mountPanel()
    await flushPromises()
    expect(calls[0]!.url).toBe('/api/admin/agencies/ag1/whatsapp')
  })

  it('shows the callback address and checklist once the number is connected', async () => {
    serve(connected)
    const wrapper = mountPanel()
    await flushPromises()
    expect((wrapper.find('[data-test="wa-url"]').element as HTMLInputElement).value).toContain('/webhook/abc')
    expect((wrapper.find('[data-test="wa-verify"]').element as HTMLInputElement).value).toBe('verify-me')
    expect(wrapper.find('[data-test="wa-step-verified"]').text()).toContain('○')
  })

  it('hides the Meta steps until the number is saved', async () => {
    serve(disconnected)
    const wrapper = mountPanel()
    await flushPromises()
    expect(wrapper.find('[data-test="wa-steps"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="wa-disconnect"]').exists()).toBe(false)
  })

  it('saves the connection with the token and secret typed in', async () => {
    const calls = serve(connected)
    const wrapper = mountPanel()
    await flushPromises()
    await wrapper.find('[data-test="wa-token"]').setValue('tok')
    await wrapper.find('[data-test="wa-secret"]').setValue('sec')
    await wrapper.find('[data-test="wa-form"]').trigger('submit')
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT')
    expect(put!.url).toBe('/api/admin/agencies/ag1/whatsapp')
    expect(JSON.parse(put!.body!)).toMatchObject({ phoneNumberId: '123', accessToken: 'tok', appSecret: 'sec' })
  })

  it('tests the connection and shows pass or fail with a plain reason for the token, the number and the webhook', async () => {
    const calls: string[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input, init) => {
        calls.push(`${init?.method ?? 'GET'} ${String(input)}`)
        const body = String(input).endsWith('/check')
          ? {
              token: { status: 'fail', reason: 'token_expired', detail: null },
              number: { status: 'skipped', reason: null, detail: null },
              webhook: { status: 'skipped', reason: null, detail: null },
              numberName: null,
            }
          : connected
        return Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }))
      }),
    )
    const wrapper = mountPanel()
    await flushPromises()
    await wrapper.find('[data-test="wa-check"]').trigger('click')
    await flushPromises()
    expect(calls).toContain('POST /api/admin/agencies/ag1/whatsapp/check')
    expect(wrapper.find('[data-test="wa-check"]').text()).toBe('Test connection')
    const token = wrapper.find('[data-test="wa-check-token"]')
    expect(token.attributes('data-status')).toBe('fail')
    expect(token.text()).toContain('Failed')
    expect(token.text()).toContain('The access token has expired')
    expect(wrapper.find('[data-test="wa-check-number"]').text()).toContain('Not tested')
    expect(wrapper.find('[data-test="wa-check-webhook"]').attributes('data-status')).toBe('skipped')
  })

  it('shows a passed test with the number as Meta knows it', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input) => {
        const pass = { status: 'pass', reason: null, detail: null }
        const body = String(input).endsWith('/check') ? { token: pass, number: pass, webhook: pass, numberName: '+961 3 555 111' } : connected
        return Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }))
      }),
    )
    const wrapper = mountPanel()
    await flushPromises()
    await wrapper.find('[data-test="wa-check"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test="wa-check-webhook"]').text()).toContain('Passed')
    expect(wrapper.find('[data-test="wa-check-number"]').text()).toContain('+961 3 555 111')
  })
})
