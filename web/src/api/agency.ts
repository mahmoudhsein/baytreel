import { getJson, putJson } from './client'

/** Brand, contacts and rules every product reads (architecture §4.3a); empty fields are null. */
export interface AgencyProfile {
  displayNameEn: string | null
  displayNameAr: string | null
  primaryColor: string | null
  website: string | null
  /** E.164 numbers. */
  officePhones: string[] | null
  whatsAppNumber: string | null
  addressLine: string | null
  refPattern: string | null
}

export const getAgencyProfile = () => getJson<AgencyProfile>('/api/agency/profile')

export const updateAgencyProfile = (profile: AgencyProfile) =>
  putJson<AgencyProfile>('/api/agency/profile', profile)
