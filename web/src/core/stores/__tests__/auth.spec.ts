import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { configureAuth } from '@/api/client'
import { useAuthStore } from '../auth'

const me = {
  id: 'u1',
  email: 'person@agency.com',
  name: null,
  language: 'en',
  isPlatformAdmin: true,
  agencies: [],
}
const future = new Date(Date.now() + 3_600_000).toISOString()

function respond(status: number, body: unknown = {}) {
  return Promise.resolve(
    new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }),
  )
}

describe('auth store', () => {
  beforeEach(() => {
    localStorage.clear()
    setActivePinia(createPinia())
  })

  afterEach(() => vi.unstubAllGlobals())

  it('keeps the session across reloads and loads who the user is', async () => {
    useAuthStore().signIn({ accessToken: 'token', expiresAt: future, me })
    setActivePinia(createPinia())
    const auth = useAuthStore()
    configureAuth({ getToken: () => auth.accessToken, onUnauthorized: () => auth.signOut() })
    const fetch = vi.fn<typeof globalThis.fetch>(() => respond(200, me))
    vi.stubGlobal('fetch', fetch)

    expect(auth.isAuthenticated).toBe(true)
    expect(await auth.ensureMeLoaded()).toBe(true)

    expect(auth.isPlatformAdmin).toBe(true)
    const [, init] = fetch.mock.calls[0] as unknown as [string, RequestInit]
    expect(new Headers(init.headers).get('Authorization')).toBe('Bearer token')
  })

  it('signs out when the API rejects the session, but keeps it when the API is unreachable', async () => {
    const auth = useAuthStore()
    auth.signIn({ accessToken: 'token', expiresAt: future, me })
    auth.me = null

    vi.stubGlobal(
      'fetch',
      vi.fn<typeof globalThis.fetch>(() => Promise.reject(new TypeError('offline'))),
    )
    expect(await auth.ensureMeLoaded()).toBe(false)
    expect(auth.isAuthenticated).toBe(true)
    expect(auth.meUnavailable).toBe(true)

    vi.stubGlobal(
      'fetch',
      vi.fn<typeof globalThis.fetch>(() => respond(401)),
    )
    await auth.ensureMeLoaded()
    expect(auth.isAuthenticated).toBe(false)
    expect(localStorage.getItem('baytreel.session')).toBeNull()
  })
})
