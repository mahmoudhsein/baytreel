import { getJson, postJson, putJson, request } from './client'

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
  /** False until the account has a password. */
  hasPassword?: boolean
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

/** Agency users sign in with their email and password. */
export function signInWithPassword(email: string, password: string): Promise<VerifyOtpResponse> {
  return postJson('/api/auth/sign-in', { email, password })
}

export interface SignUpInput {
  /** The code BaytReel gave the agency, e.g. CEDA-7K4Q9M. */
  agencyCode: string
  email: string
  password: string
  name: string
  language: string
}

/** Creates the account, joins the agency the code belongs to, and signs in. */
export function signUp(input: SignUpInput): Promise<VerifyOtpResponse> {
  return postJson('/api/auth/sign-up', input)
}

/** `currentPassword` can be left out only while the account has no password yet. */
export async function changePassword(currentPassword: string, newPassword: string): Promise<void> {
  await putJson('/api/me/password', { currentPassword, newPassword }, false)
}

export function getMe(): Promise<Me> {
  return getJson('/api/me')
}

/** Ends this session on the server; the token stops working everywhere it was copied. */
export async function signOutSession(): Promise<void> {
  await request('/api/auth/sign-out', { method: 'POST' })
}
