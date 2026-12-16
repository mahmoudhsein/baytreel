import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import AssistantSettingsView from '../AssistantSettingsView.vue'

const settings = {
  greeting: null,
  areaRules: [],
  roundRobin: false,
}
function serve() {
  const calls: { url: string; method: string; body: string | null }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push({ url, method, body: typeof init?.body === 'string' ? init.body : null })
      const body = url.includes('/whatsapp/status') ? { connected: true } : url.includes('/team') ? [{ userId: 'u1', name: 'Rita' }] : settings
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

  it('has no "Who follows up" agent codes, and area rules and sharing the rest are hidden for now', async () => {
    serve()
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.find('[data-test="add-code"]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Who follows up')
    expect(wrapper.find('[data-test="add-area"]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Share the rest evenly')
  })

  it('has no Meta or WhatsApp connection details for agency staff', async () => {
    const calls = serve()
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.find('[data-test="wa-form"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="wa-token"]').exists()).toBe(false)
    // Only the simple status is read; never the admin connection.
    expect(calls.filter((c) => c.url.includes('/whatsapp')).map((c) => c.url)).toEqual(['/api/assistant/whatsapp/status'])
  })

  it('tells staff only whether WhatsApp is connected', async () => {
    serve()
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.find('[data-test="wa-status"]').text()).toBe('WhatsApp connected')
  })

  it('has no office hours and sends none', async () => {
    const calls = serve()
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.find('[data-test="hours-mon"]').exists()).toBe(false)
    await wrapper.find('[data-test="settings-form"]').trigger('submit')
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT' && c.url.endsWith('/settings'))
    const body = JSON.parse(put!.body!)
    expect(body).not.toHaveProperty('officeHours')
    expect(body).not.toHaveProperty('outOfHoursEn')
    expect(body).not.toHaveProperty('autoReply')
    expect(body).not.toHaveProperty('replyLanguage')
  })

  it('shows only a name and a welcome message, with an example inside each box', async () => {
    serve()
    const wrapper = mount(AssistantSettingsView, { global: { plugins: [i18n] } })
    await flushPromises()
    expect(wrapper.text()).not.toContain('Replies')
    expect(wrapper.find('#s-signoff').exists()).toBe(false)
    expect(wrapper.find('#s-hand-en').exists()).toBe(false)
    expect(wrapper.find('[data-test="settings-assistant-name"]').attributes('placeholder')).toBe('Nour')
    expect(wrapper.find('[data-test="settings-greeting"]').attributes('placeholder')).toContain('Hello!')
  })
})
