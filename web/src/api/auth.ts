import { getJson, postJson, request } from './client'

export type MemberRole = 'owner' | 'manager' | 'agent' | 'viewer'

export interface MyAgency {
  id: string
  name: string
  slug: string
  role: MemberRole
}

export interface Me {
  id: string
  phoneNumber: string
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
  phoneNumber: string
  resendAfterSeconds: number
  expiresInSeconds: number
}

export interface VerifyOtpResponse {
  accessToken: string
  expiresAt: string
  me: Me
}

export function requestOtp(phoneNumber: string, language: string): Promise<RequestOtpResponse> {
  return postJson('/api/auth/otp/request', { phoneNumber, language })
}

export function verifyOtp(phoneNumber: string, code: string): Promise<VerifyOtpResponse> {
  return postJson('/api/auth/otp/verify', { phoneNumber, code })
}

export function getMe(): Promise<Me> {
  return getJson('/api/me')
}

/** Ends this session on the server; the token stops working everywhere it was copied. */
export async function signOutSession(): Promise<void> {
  await request('/api/auth/sign-out', { method: 'POST' })
}
