import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import AssistantSettingsView from '../AssistantSettingsView.vue'

const settings = {
  greeting: null,
  signoff: null,
  replyLanguage: 'auto',
  officeHours: [],
  outOfHoursEn: null,
  outOfHoursAr: null,
  handoffEn: null,
  handoffAr: null,
  autoReply: false,
  agentCodes: {},
  areaRules: [],
  roundRobin: false,
}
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

function serve(whatsapp: unknown) {
  const calls: { url: string; method: string; body: string | null }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push({ url, method, body: typeof init?.body === 'string' ? init.body : null })
      const body = url.includes('/team')
        ? [{ userId: 'u1', name: 'Rita' }]
        : url.includes('/whatsapp')
          ? whatsapp
          : settings
      return Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }))
    }),
  )
  return calls
}

describe('Assistant settings', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows the callback address and checklist once the number is connected', async () => {
    serve(connected)
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect((wrapper.find('[data-test="wa-url"]').element as HTMLInputElement).value).toContain('/webhook/abc')
    expect((wrapper.find('[data-test="wa-verify"]').element as HTMLInputElement).value).toBe('verify-me')
    expect(wrapper.find('[data-test="wa-step-verified"]').text()).toContain('○')
  })

  it('shows only agent codes under "Who follows up"; area rules and sharing the rest are hidden for now', async () => {
    serve(disconnected)
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.find('[data-test="add-code"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="add-area"]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Share the rest evenly')
  })

  it('saves the agents with their phone, and the office phone, for WhatsApp alerts', async () => {
    const calls = serve(disconnected)
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    await wrapper.find('[data-test="add-agent"]').trigger('click')
    const inputs = wrapper.find('[data-test="agent-row"]').findAll('input')
    await inputs[0]!.setValue('AB')
    await inputs[1]!.setValue('Ali')
    await inputs[2]!.setValue('03 111222')
    await wrapper.find('#s-alert-phone').setValue('01 234567')
    await wrapper.find('[data-test="settings-form"]').trigger('submit')
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT' && c.url.endsWith('/settings'))
    const body = JSON.parse(put!.body!)
    expect(body.agents).toEqual([{ code: 'AB', name: 'Ali', phone: '03 111222' }])
    expect(body.alertPhone).toBe('01 234567')
  })

  it('hides the Meta steps until the number is saved', async () => {
    serve(disconnected)
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.find('[data-test="wa-steps"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="wa-disconnect"]').exists()).toBe(false)
  })

  it('saves the connection with the token and secret typed in', async () => {
    const calls = serve(connected)
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    await wrapper.find('[data-test="wa-token"]').setValue('tok')
    await wrapper.find('[data-test="wa-secret"]').setValue('sec')
    await wrapper.find('[data-test="wa-form"]').trigger('submit')
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT' && c.url.includes('/whatsapp'))
    expect(JSON.parse(put!.body!)).toMatchObject({ phoneNumberId: '123', accessToken: 'tok', appSecret: 'sec' })
  })

  it('sends office hours only for the days switched on, and nothing when none is', async () => {
    const calls = serve(disconnected)
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    await wrapper.find('[data-test="settings-form"]').trigger('submit')
    await flushPromises()
    const first = calls.filter((c) => c.method === 'PUT' && c.url.endsWith('/settings'))[0]
    expect(JSON.parse(first!.body!).officeHours).toEqual([])
    await wrapper.find('[data-test="hours-mon"]').setValue(true)
    await wrapper.find('[data-test="settings-auto"]').setValue(true)
    await wrapper.find('[data-test="settings-form"]').trigger('submit')
    await flushPromises()
    const second = calls.filter((c) => c.method === 'PUT' && c.url.endsWith('/settings'))[1]
    const body = JSON.parse(second!.body!)
    expect(body.autoReply).toBe(true)
    expect(body.officeHours).toHaveLength(7)
    expect(body.officeHours[0]).toEqual({ day: 'mon', open: '09:00', close: '17:00' })
    expect(body.officeHours[1]).toEqual({ day: 'tue', open: null, close: null })
  })
})
