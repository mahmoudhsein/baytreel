import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { i18n } from '@/i18n'
import { configureAuth } from '@/api/client'
import type { MemberRole } from '@/api/auth'
import { useAuthStore } from '@/core/stores/auth'
import ListingComments from '../ListingComments.vue'

function json(status: number, body: unknown = {}) {
  return new Response(status === 204 ? null : JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function signIn(role: MemberRole) {
  const auth = useAuthStore()
  auth.signIn({
    accessToken: 't',
    expiresAt: new Date(Date.now() + 60_000).toISOString(),
    me: {
      id: 'u1',
      email: 'rana@agency.example',
      name: 'Rana Khoury',
      language: 'en',
      isPlatformAdmin: false,
      agencies: [{ id: 'a1', name: 'Demo Realty', slug: 'demo', role }],
    },
  })
  configureAuth({
    getToken: () => auth.accessToken,
    getAgencyId: () => auth.currentAgency?.id ?? null,
    onUnauthorized: () => auth.signOut(),
  })
}

const comment = (id: string, body: string, canDelete = true) => ({
  id,
  listingId: 'l1',
  body,
  authorUserId: 'u1',
  authorName: 'Rana Khoury',
  createdAt: '2026-12-07T10:14:00Z',
  canDelete,
})

describe('Listing comments', () => {
  let calls: { key: string; body: unknown }[]
  let answers: Record<string, () => Response>

  beforeEach(() => {
    setActivePinia(createPinia())
    i18n.global.locale.value = 'en'
    calls = []
    answers = {}
    vi.stubGlobal(
      'fetch',
      vi.fn((url: string, init?: RequestInit) => {
        const key = `${init?.method ?? 'GET'} ${url}`
        calls.push({ key, body: init?.body ? JSON.parse(String(init.body)) : undefined })
        const answer = answers[key]
        return Promise.resolve(answer ? answer() : json(404, { errorCode: 'not_found' }))
      }),
    )
  })

  afterEach(() => vi.unstubAllGlobals())

  it('lets an agent add and delete a comment', async () => {
    signIn('staff')
    answers['GET /api/fix/listings/l1/comments'] = () => json(200, [])
    answers['POST /api/fix/listings/l1/comments'] = () =>
      json(200, comment('c1', 'Owner confirmed it is for rent.'))
    answers['DELETE /api/fix/comments/c1'] = () => json(204)

    const wrapper = mount(ListingComments, {
      props: { listingId: 'l1' },
      global: { plugins: [i18n] },
    })
    await flushPromises()
    expect(wrapper.find('[data-test=no-comments]').exists()).toBe(true)

    await wrapper.find('[data-test=comment-input]').setValue('  Owner confirmed it is for rent.  ')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls[calls.length - 1]).toEqual({
      key: 'POST /api/fix/listings/l1/comments',
      body: { body: 'Owner confirmed it is for rent.' },
    })
    expect(wrapper.find('[data-test=comment-c1]').text()).toContain('Rana Khoury')
    expect((wrapper.find('[data-test=comment-input]').element as HTMLInputElement).value).toBe('')

    await wrapper.find('[data-test=delete-comment]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=comment-c1]').exists()).toBe(false)
  })

  it('shows viewers the comments without the box', async () => {
    signIn('viewer')
    answers['GET /api/fix/listings/l1/comments'] = () =>
      json(200, [comment('c1', 'Called the owner.', false)])

    const wrapper = mount(ListingComments, {
      props: { listingId: 'l1' },
      global: { plugins: [i18n] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('Called the owner.')
    expect(wrapper.find('form').exists()).toBe(false)
    expect(wrapper.find('[data-test=delete-comment]').exists()).toBe(false)
  })
})
