import { getJson, postEmpty, postJson, putJson } from './client'

export type LeadStatus = 'new' | 'waiting' | 'closed'
export type LeadChannel = 'whatsapp' | 'call' | 'other'
export type MessageSide = 'lead' | 'team'

export interface LeadSummary {
  id: string
  number: number
  name: string | null
  channel: LeadChannel
  status: LeadStatus
  lastMessage: string | null
  lastActivityAt: string
}

export interface LeadsOverview {
  counts: { new: number; waiting: number; closed: number }
  items: LeadSummary[]
}

export interface LeadMessage {
  id: string
  side: MessageSide
  /** What was said; untrusted, shown as plain text only. */
  text: string
  createdAt: string
}

export type SearchState = 'none' | 'searching' | 'done' | 'failed'

/** What was understood from the lead's request; anything they didn't say is null. */
export interface LeadWants {
  dealType: 'sale' | 'rent' | null
  category: string | null
  area: string | null
  maxPrice: number | null
  bedrooms: number | null
}

/** The reply BaytReel drafted for the lead; text is null when there is none (error says why). */
export interface LeadDraft {
  text: string | null
  error: string | null
}

export interface LeadSearch {
  state: SearchState
  /** Why the search failed, e.g. budget_exceeded. */
  error: string | null
  wants: LeadWants | null
  matches: PropertyMatch[]
  draft: LeadDraft
}

export interface Lead {
  id: string
  number: number
  name: string | null
  phone: string | null
  channel: LeadChannel
  status: LeadStatus
  note: string | null
  messages: LeadMessage[]
  search: LeadSearch
  createdAt: string
  lastActivityAt: string
}

export const getLeads = () => getJson<LeadsOverview>('/api/assistant/leads')
export const getLead = (id: string) => getJson<Lead>(`/api/assistant/leads/${id}`)
export const createLead = (body: {
  name?: string
  phone?: string
  channel?: LeadChannel
  message?: string
}) => postJson<Lead>('/api/assistant/leads', body)
export const updateLead = (
  id: string,
  body: { name: string; phone: string; channel: LeadChannel; note: string },
) => putJson<Lead>(`/api/assistant/leads/${id}`, body)
export const addLeadMessage = (id: string, side: MessageSide, text: string) =>
  postJson<Lead>(`/api/assistant/leads/${id}/messages`, { side, text })
export const setLeadStatus = (id: string, status: LeadStatus) =>
  postJson<Lead>(`/api/assistant/leads/${id}/status`, { status })

/** A listing from the agency's own catalog that fits a request. */
export interface PropertyMatch {
  id: string
  ref: string | null
  title: string | null
  dealType: string | null
  category: string | null
  location: string | null
  priceAmount: number | null
  priceCurrency: string | null
  pricePeriod: 'total' | 'monthly' | 'yearly' | null
  bedrooms: number | null
  photoUrl: string | null
  /** The listing's page on the agency's own website, when a source has it. */
  listingUrl: string | null
}

export const searchLead = (id: string) => postJson<Lead>(`/api/assistant/leads/${id}/search`, {})

/** Records that staff copied the drafted reply to send it. */
export const markDraftCopied = (id: string) => postEmpty(`/api/assistant/leads/${id}/draft-copied`)
