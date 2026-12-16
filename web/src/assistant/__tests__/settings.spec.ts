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
      const body = url.includes('/team') ? [{ userId: 'u1', name: 'Rita' }] : settings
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
    expect(calls.some((c) => c.url.includes('/whatsapp'))).toBe(false)
  })

  it('sends office hours only for the days switched on, and nothing when none is', async () => {
    const calls = serve()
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
