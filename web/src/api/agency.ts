import type { MemberRole } from './auth'
import { getJson, putJson } from './client'

export type ProductName = 'fix' | 'studio' | 'assistant'

/** The current agency (X-Agency-Id) with the products it has now. */
export interface AgencyInfo {
  id: string
  name: string
  slug: string
  role: MemberRole
  products: ProductName[]
  /** The names from the agency's profile, when it set them. */
  displayNameEn?: string | null
  displayNameAr?: string | null
}

export const getAgency = () => getJson<AgencyInfo>('/api/agency')

/** Brand, contacts and rules every product reads (architecture §4.3a); empty fields are null. */
export interface AgencyProfile {
  displayNameEn: string | null
  displayNameAr: string | null
  primaryColor: string | null
  website: string | null
  /** E.164 numbers; no longer edited on the profile page (an update that leaves it out keeps them). */
  officePhones?: string[] | null
  whatsAppNumber: string | null
  addressLine: string | null
  /** Listings listed longer ago than this many months get a "still available?" check; 0 turns it off. */
  outdatedAfterMonths?: number
  /** Agents told on their own WhatsApp when a lead on their REF needs a person (agents never sign in). */
  agents?: AgentContact[]
  /** The office number told when the REF names no listed agent. */
  alertPhone?: string | null
  alertPhoneOptedOut?: boolean
}

export interface AgentContact {
  code: string
  name?: string | null
  phone: string
  /** The agent replied STOP; set by the server. */
  optedOut?: boolean
}

export const getAgencyProfile = () => getJson<AgencyProfile>('/api/agency/profile')

export const updateAgencyProfile = (profile: AgencyProfile) =>
  putJson<AgencyProfile>('/api/agency/profile', profile)
