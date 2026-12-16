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
  autoReply: false,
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
})
