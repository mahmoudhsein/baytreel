import type { RouteLocationNormalized, RouteLocationRaw } from 'vue-router'

declare module 'vue-router' {
  interface RouteMeta {
    /** Only for signed-in users. */
    requiresAuth?: boolean
    /** List and detail share one page: opening another item keeps the page mounted. */
    listDetail?: boolean
    /** Only while working in an agency (own or support view); the API answers agency_required otherwise. */
    requiresAgency?: boolean
    /** Only for platform admins; everyone else sees "not found", like the API's 404. */
    requiresAdmin?: boolean
    /** Only for signed-out visitors (sign-in screen). */
    guestOnly?: boolean
    /** Shown without the app's sidebar and tab bar. */
    bare?: boolean
    /** i18n key of the page title in the top bar. */
    titleKey?: string
    /** The navigation entry this page belongs to, when it isn't the entry itself. */
    section?: string
  }
}

export interface SessionState {
  isAuthenticated: boolean
  isPlatformAdmin: boolean
  /** Whether there is an agency to work in; when unknown, agency pages are allowed. */
  hasAgency?: boolean
}

/** Where a navigation should go given the session: `true` to continue, or a redirect. */
export function resolveNavigation(
  to: Pick<RouteLocationNormalized, 'name' | 'meta' | 'fullPath'>,
  session: SessionState,
): true | RouteLocationRaw {
  if ((to.meta.requiresAuth || to.meta.requiresAdmin) && !session.isAuthenticated) {
    return { name: 'sign-in', query: { redirect: to.fullPath } }
  }
  if (to.meta.requiresAdmin && !session.isPlatformAdmin) {
    return { name: 'not-found', params: { path: to.fullPath.slice(1).split('/') } }
  }
  if (to.meta.guestOnly && session.isAuthenticated) {
    return { name: 'home' }
  }
  // Staff without an agency (for example right after ending a support view) go to Admin.
  if (to.meta.requiresAgency && session.isAuthenticated && session.hasAgency === false) {
    return { name: session.isPlatformAdmin ? 'admin-agencies' : 'home' }
  }
  return true
}
