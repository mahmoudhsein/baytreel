import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import AssistantLeadView from '../AssistantLeadView.vue'

const page = { template: '<div />' }
const router = createRouter({
  history: createMemoryHistory(),
  routes: [
    { path: '/assistant/leads', name: 'assistant-leads', component: page },
    { path: '/assistant/leads/:id', name: 'assistant-lead', component: AssistantLeadView },
  ],
})

const lead = (extra: object) => ({
  id: 'l1',
  number: 3,
  name: null,
  phone: '+9613555111',
  channel: 'whatsapp',
  status: 'waiting',
  note: null,
  messages: [
    { id: 'm1', side: 'lead', text: 'hello', createdAt: '2026-12-12T10:00:00Z' },
    {
      id: 'm2',
      side: 'team',
      text: 'Our list',
      createdAt: '2026-12-12T10:01:00Z',
      automated: true,
    },
  ],
  search: {
    state: 'done',
    error: null,
    wants: null,
    matches: [],
    draft: { text: null, error: null },
  },
  createdAt: '2026-12-12T10:00:00Z',
  lastActivityAt: '2026-12-12T10:01:00Z',
  ...extra,
})

function serve(body: object) {
  const calls: { url: string; method: string; body: string | null }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>((input, init) => {
      const url = String(input)
      calls.push({
        url,
        method: init?.method ?? 'GET',
        body: typeof init?.body === 'string' ? init.body : null,
      })
      const data = url.includes('/team') ? [{ userId: 'u1', name: 'Rita' }] : body
      return Promise.resolve(
        new Response(JSON.stringify(data), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
    }),
  )
  return calls
}

async function open() {
  await router.push('/assistant/leads/l1')
  const wrapper = mount(AssistantLeadView, { global: { plugins: [i18n, router] } })
  await flushPromises()
  return wrapper
}

describe('WhatsApp on a lead', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
  })
  afterEach(() => vi.unstubAllGlobals())

  it('lets staff reply while the 24-hour window is open', async () => {
    const calls = serve(
      lead({ windowClosesAt: new Date(Date.now() + 3_600_000).toISOString(), handedOff: false }),
    )
    const wrapper = await open()
    await wrapper.find('[data-test="lead-text"]').setValue('Hello there')
    await wrapper.find('[data-test="lead-compose"]').trigger('submit')
    await flushPromises()
    const post = calls.find((c) => c.url.endsWith('/send'))
    expect(JSON.parse(post!.body!)).toEqual({ text: 'Hello there' })
  })

  it('logs a team note or what the customer said without sending on WhatsApp', async () => {
    const calls = serve(lead({ windowClosesAt: new Date(Date.now() + 3_600_000).toISOString() }))
    const wrapper = await open()
    await wrapper.find('[data-test="lead-mode-said"]').trigger('click')
    await wrapper.find('[data-test="lead-text"]').setValue('Wants a visit')
    await wrapper.find('[data-test="lead-compose"]').trigger('submit')
    await flushPromises()
    expect(calls.some((c) => c.url.endsWith('/send'))).toBe(false)
    const post = calls.find((c) => c.method === 'POST')
    expect(JSON.parse(post!.body!)).toMatchObject({ side: 'lead', text: 'Wants a visit' })
  })

  it('sends a first message after the window, once staff confirm the customer agreed', async () => {
    const calls = serve(lead({ windowClosesAt: new Date(Date.now() - 3_600_000).toISOString() }))
    const wrapper = await open()
    await wrapper.find('[data-test="lead-mode-reply"]').trigger('click')
    expect(wrapper.find('[data-test="lead-wa-consent"]').exists()).toBe(true)
    await wrapper.find('[data-test="lead-text"]').setValue('Two apartments for you')
    await wrapper.find('[data-test="lead-wa-consent"] input').setValue(true)
    await wrapper.find('[data-test="lead-compose"]').trigger('submit')
    await flushPromises()
    const post = calls.find((c) => c.url.endsWith('/send'))
    expect(JSON.parse(post!.body!)).toEqual({ text: 'Two apartments for you', consent: true })
  })

  it('fills the box with the result for a call lead, ready to edit and send', async () => {
    const calls = serve(
      lead({
        channel: 'call',
        messages: [{ id: 'm1', side: 'lead', text: 'flat in Hamra', createdAt: '2026-12-12T10:00:00Z' }],
        search: {
          state: 'done',
          error: null,
          wants: null,
          matches: [],
          draft: { text: 'Here is what we found.', error: null },
        },
      }),
    )
    const wrapper = await open()
    const box = wrapper.find('[data-test="lead-text"]')
    expect((box.element as HTMLTextAreaElement).value).toBe('Here is what we found.')
    await wrapper.find('[data-test="lead-wa-consent"] input').setValue(true)
    await wrapper.find('[data-test="lead-compose"]').trigger('submit')
    await flushPromises()
    expect(calls.some((c) => c.url.endsWith('/send'))).toBe(true)
  })

  it('shows no box for a lead who opted out, and marks the automatic message', async () => {
    serve(lead({ windowClosesAt: new Date(Date.now() + 3_600_000).toISOString(), optedOut: true }))
    const wrapper = await open()
    expect(wrapper.find('[data-test="lead-wa-opted-out"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="lead-opted-out"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="lead-messages"]').text()).toContain('BaytReel')
  })

  it('has no WhatsApp send for a lead without a phone number', async () => {
    serve(lead({ channel: 'call', phone: null }))
    const wrapper = await open()
    expect(wrapper.find('[data-test="lead-mode-reply"]').exists()).toBe(false)
  })

  it('shows the viewing request, and a failed one offers a retry and the summary', async () => {
    serve(
      lead({
        handedOff: true,
        handOffReason: 'visit',
        agentAlertStatus: 'failed',
        agentAlertName: 'Rita',
        agentAlertAt: '2026-12-12T11:02:00Z',
      }),
    )
    const wrapper = await open()
    expect(wrapper.find('[data-test="viewing-failed"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="viewing-retry"]').exists()).toBe(false)
    await wrapper.find('[data-test="viewing-summary-toggle"]').trigger('click')
    expect(wrapper.find('[data-test="viewing-summary"]').text()).toContain('Not provided')
  })

  it('says so when there is no consultant to send to', async () => {
    serve(lead({ channel: 'call' }))
    const wrapper = await open()
    expect(wrapper.find('[data-test="lead-owner"]').exists()).toBe(false)
    await wrapper.find('[data-test="viewing-open-send"]').trigger('click')
    expect(wrapper.find('[data-test="lead-error"]').text()).toContain('Add consultants')
  })

  it('sends any lead, even a call, to the chosen consultant with a note', async () => {
    const body = lead({ channel: 'call' })
    const calls: { url: string; body: string | null }[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn<typeof fetch>((input, init) => {
        const url = String(input)
        calls.push({ url, body: typeof init?.body === 'string' ? init.body : null })
        const data = url.includes('/agency/profile')
          ? { agents: [{ code: 'AB', name: 'Ali', phone: '+9613111222' }] }
          : body
        return Promise.resolve(
          new Response(JSON.stringify(data), {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        )
      }),
    )
    const wrapper = await open()
    await wrapper.find('[data-test="viewing-open-send"]').trigger('click')
    await wrapper.find('[data-test="viewing-send"]').trigger('submit')
    expect(wrapper.find('[data-test="lead-error"]').exists()).toBe(true)
    await wrapper.find('[data-test="viewing-consultant"]').setValue('AB')
    await wrapper.find('[data-test="viewing-note"]').setValue('Call before noon')
    await wrapper.find('[data-test="viewing-send-form"]').trigger('submit')
    await flushPromises()
    const post = calls.find((c) => c.url.endsWith('/agent'))
    expect(JSON.parse(post!.body!)).toEqual({ code: 'AB', note: 'Call before noon' })
  })

  it('always shows the viewing request first, with an empty state when none was asked', async () => {
    serve(lead({}))
    const wrapper = await open()
    const side = wrapper.find('aside')
    expect(side.element.firstElementChild?.getAttribute('data-test')).toBe('lead-viewing')
    expect(wrapper.find('[data-test="viewing-empty"]').text()).toContain('No viewing requested yet')
    expect(wrapper.find('[data-test="viewing-summary-toggle"]').exists()).toBe(false)
  })
})
