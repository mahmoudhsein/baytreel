import { describe, expect, it } from 'vitest'
import { resolveNavigation } from '../guard'

const admin = { name: 'admin', meta: { requiresAdmin: true }, fullPath: '/admin' }
const signIn = { name: 'sign-in', meta: { guestOnly: true }, fullPath: '/sign-in' }

describe('resolveNavigation', () => {
  it('sends signed-out visitors of the admin page to sign-in, then back', () => {
    expect(resolveNavigation(admin, { isAuthenticated: false, isPlatformAdmin: false })).toEqual({
      name: 'sign-in',
      query: { redirect: '/admin' },
    })
  })

  it('shows "not found" to signed-in users who are not platform admins', () => {
    expect(
      resolveNavigation(admin, { isAuthenticated: true, isPlatformAdmin: false }),
    ).toMatchObject({
      name: 'not-found',
    })
  })

  it('lets platform admins in and keeps signed-in users off the sign-in screen', () => {
    expect(resolveNavigation(admin, { isAuthenticated: true, isPlatformAdmin: true })).toBe(true)
    expect(resolveNavigation(signIn, { isAuthenticated: true, isPlatformAdmin: false })).toEqual({
      name: 'home',
    })
  })

  it('sends people without an agency off agency pages: staff to Admin, others home', () => {
    const review = {
      name: 'fix-queue',
      fullPath: '/fix/review',
      meta: { requiresAuth: true, requiresAgency: true },
    }
    const session = { isAuthenticated: true, hasAgency: false }

    expect(resolveNavigation(review, { ...session, isPlatformAdmin: true })).toEqual({
      name: 'admin-agencies',
    })
    expect(resolveNavigation(review, { ...session, isPlatformAdmin: false })).toEqual({
      name: 'home',
    })
    expect(
      resolveNavigation(review, { isAuthenticated: true, isPlatformAdmin: false, hasAgency: true }),
    ).toBe(true)
  })
})
