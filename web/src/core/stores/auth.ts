import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import {
  getMe,
  type Impersonation,
  type Me,
  type MemberRole,
  type VerifyOtpResponse,
} from '@/api/auth'
import { ApiError } from '@/api/client'

const STORAGE_KEY = 'baytreel.session'

export interface CurrentAgency {
  id: string
  name: string
  role: MemberRole
  /** A platform admin's support view: every write is refused. */
  readOnly: boolean
}

interface StoredSession {
  accessToken: string
  expiresAt: string
}

function readSession(): StoredSession | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    return raw ? (JSON.parse(raw) as StoredSession) : null
  } catch {
    return null
  }
}

function writeSession(session: StoredSession | null) {
  try {
    if (session) localStorage.setItem(STORAGE_KEY, JSON.stringify(session))
    else localStorage.removeItem(STORAGE_KEY)
  } catch {
    // Without storage the session lasts until the tab closes.
  }
}

/** The signed-in user's session (token kept in storage) and who they are (loaded from the API). */
export const useAuthStore = defineStore('auth', () => {
  const session = ref<StoredSession | null>(readSession())
  const me = ref<Me | null>(null)
  /** The saved session couldn't be checked because the API was unreachable; it is kept. */
  const meUnavailable = ref(false)

  const accessToken = computed(() => session.value?.accessToken ?? null)
  const isAuthenticated = computed(
    () => !!session.value && new Date(session.value.expiresAt).getTime() > Date.now(),
  )
  const isPlatformAdmin = computed(() => me.value?.isPlatformAdmin ?? false)
  const impersonation = computed(() => me.value?.impersonation ?? null)

  /**
   * The agency the app works in: the one a support view opened (read-only), otherwise the user's
   * first agency. Switching between several agencies comes later.
   */
  const currentAgency = computed<CurrentAgency | null>(() => {
    const view = impersonation.value
    if (view) return { id: view.agencyId, name: view.agencyName, role: 'viewer', readOnly: true }
    const first = me.value?.agencies[0]
    return first ? { id: first.id, name: first.name, role: first.role, readOnly: false } : null
  })
  /** Owners and managers change agency settings; support views never write. */
  const canManageAgency = computed(
    () =>
      !!currentAgency.value &&
      !currentAgency.value.readOnly &&
      (currentAgency.value.role === 'owner' || currentAgency.value.role === 'manager'),
  )

  /** Agents and up decide on findings (Fix review); viewers and support views only read. */
  const canReview = computed(
    () =>
      !!currentAgency.value &&
      !currentAgency.value.readOnly &&
      currentAgency.value.role !== 'viewer',
  )

  /** Records the admin's support view after it starts or stops on the server. */
  function setImpersonation(value: Impersonation | null) {
    if (me.value) me.value = { ...me.value, impersonation: value }
  }

  function signIn(result: VerifyOtpResponse) {
    session.value = { accessToken: result.accessToken, expiresAt: result.expiresAt }
    me.value = result.me
    writeSession(session.value)
  }

  function signOut() {
    session.value = null
    me.value = null
    meUnavailable.value = false
    writeSession(null)
  }

  /**
   * Loads the user once per app start when a saved session exists. Only a rejected session (401)
   * signs out; when the API can't be reached the session is kept and `meUnavailable` is set.
   */
  async function ensureMeLoaded(): Promise<boolean> {
    if (!isAuthenticated.value || me.value) {
      meUnavailable.value = false
      return true
    }
    try {
      me.value = await getMe()
      meUnavailable.value = false
      return true
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) {
        signOut()
        return true
      }
      meUnavailable.value = true
      return false
    }
  }

  return {
    accessToken,
    me,
    meUnavailable,
    isAuthenticated,
    isPlatformAdmin,
    impersonation,
    currentAgency,
    canManageAgency,
    canReview,
    setImpersonation,
    signIn,
    signOut,
    ensureMeLoaded,
  }
})
