import { getJson, postJson, request } from './client'

/** Agencies have one role; viewer is only a platform admin's support view. */
export type MemberRole = 'staff' | 'viewer'

export interface MyAgency {
  id: string
  name: string
  slug: string
  role: MemberRole
}

export interface Me {
  id: string
  /** The sign-in email (null only for an account from phone sign-in that has none yet). */
  email: string | null
  name: string | null
  language: string
  isPlatformAdmin: boolean
  agencies: MyAgency[]
  /** A platform admin's open support views (read-only), one per agency, oldest first. */
  impersonations?: Impersonation[]
}

export interface Impersonation {
  id: string
  agencyId: string
  agencyName: string
  reason: string
  startedAt: string
  expiresAt: string
}

export interface RequestOtpResponse {
  /** The address as the API stored it (trimmed, lowercase). */
  email: string
  resendAfterSeconds: number
  expiresInSeconds: number
}

export interface VerifyOtpResponse {
  accessToken: string
  expiresAt: string
  me: Me
}

export function requestOtp(email: string, language: string): Promise<RequestOtpResponse> {
  return postJson('/api/auth/otp/request', { email, language })
}

export function verifyOtp(email: string, code: string): Promise<VerifyOtpResponse> {
  return postJson('/api/auth/otp/verify', { email, code })
}

export function getMe(): Promise<Me> {
  return getJson('/api/me')
}

/** Ends this session on the server; the token stops working everywhere it was copied. */
export async function signOutSession(): Promise<void> {
  await request('/api/auth/sign-out', { method: 'POST' })
}
