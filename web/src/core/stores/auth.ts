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
/** The agency last chosen in the side menu, so a reload stays on it. */
const AGENCY_KEY = 'baytreel.agency'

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

function readAgency(): string | null {
  try {
    return localStorage.getItem(AGENCY_KEY)
  } catch {
    return null
  }
}

function writeAgency(id: string | null) {
  try {
    if (id) localStorage.setItem(AGENCY_KEY, id)
    else localStorage.removeItem(AGENCY_KEY)
  } catch {
    // Without storage the choice lasts until the tab closes.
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
  const impersonations = computed(() => me.value?.impersonations ?? [])
  const selectedAgencyId = ref<string | null>(readAgency())

  /**
   * The open support view the app is showing, if any: the one chosen in the side menu, otherwise the
   * last one opened. Support views are read-only.
   */
  const impersonation = computed<Impersonation | null>(() => {
    const views = impersonations.value
    if (views.length === 0) return null
    // Their own agency, chosen after a support view opened, is shown as itself.
    if (
      me.value?.agencies.some((a) => a.id === selectedAgencyId.value) &&
      !views.some((v) => v.agencyId === selectedAgencyId.value)
    )
      return null
    return views.find((v) => v.agencyId === selectedAgencyId.value) ?? views[views.length - 1]!
  })

  /**
   * The agency the app works in: the support view being shown, otherwise the agency the user chose
   * (choose-agency screen or the switcher), otherwise their first.
   */
  const currentAgency = computed<CurrentAgency | null>(() => {
    const view = impersonation.value
    if (view) return { id: view.agencyId, name: view.agencyName, role: 'viewer', readOnly: true }
    const agencies = me.value?.agencies ?? []
    const chosen = agencies.find((a) => a.id === selectedAgencyId.value) ?? agencies[0]
    return chosen ? { id: chosen.id, name: chosen.name, role: chosen.role, readOnly: false } : null
  })

  /** Members of more than one agency pick one after signing in, unless they already chose one. */
  const needsAgencyChoice = computed(() => {
    const agencies = me.value?.agencies ?? []
    return agencies.length > 1 && !agencies.some((a) => a.id === selectedAgencyId.value)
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

  /** Works in this agency: one of the user's own, or an open support view. */
  function selectAgency(agencyId: string) {
    selectedAgencyId.value = agencyId
    writeAgency(agencyId)
  }

  /** Records a support view that started on the server (replacing that agency's old one) and shows it. */
  function addImpersonation(view: Impersonation) {
    if (!me.value) return
    const others = impersonations.value.filter((v) => v.agencyId !== view.agencyId)
    me.value = { ...me.value, impersonations: [...others, view] }
    selectAgency(view.agencyId)
  }

  /** Forgets a support view that ended on the server. */
  function removeImpersonation(id: string) {
    if (!me.value) return
    me.value = { ...me.value, impersonations: impersonations.value.filter((v) => v.id !== id) }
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
    impersonations,
    impersonation,
    currentAgency,
    needsAgencyChoice,
    canManageAgency,
    canReview,
    selectAgency,
    addImpersonation,
    removeImpersonation,
    signIn,
    signOut,
    ensureMeLoaded,
  }
})
