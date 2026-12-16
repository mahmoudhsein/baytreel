import { deleteJson, getJson, postEmpty, postJson, putJson } from './client'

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
  ownerName?: string | null
  followUpOn?: string | null
  /** The signed-in person follows this lead up. */
  mine?: boolean
  /** Open, and its follow-up day is today or has passed. */
  due?: boolean
  /** Waiting for follow-up for more than a day. */
  stale?: boolean
  /** Needs a person but its REF named no listed agent: staff pick one. */
  needsAgent?: boolean
}

export interface LeadsOverview {
  counts: { new: number; waiting: number; closed: number }
  today?: { due: number; stale: number; mine: number }
  items: LeadSummary[]
}

export interface TeamMember {
  userId: string
  name: string
}

export interface LeadMessage {
  id: string
  side: MessageSide
  /** What was said; untrusted, shown as plain text only. */
  text: string
  createdAt: string
  /** BaytReel sent it on its own. */
  automated?: boolean
  /** Why a WhatsApp message could not be sent (window_closed, opted_out, ...). */
  sendError?: string | null
  /** The lead's voice note, shown as the words it was turned into. */
  transcribed?: boolean
  /** The first message of a new session with the same lead: shown after a divider. */
  newSession?: boolean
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
  ownerUserId?: string | null
  followUpOn?: string | null
  messages: LeadMessage[]
  search: LeadSearch
  createdAt: string
  lastActivityAt: string
  /** A person has taken over: BaytReel stays silent on this chat. */
  handedOff?: boolean
  optedOut?: boolean
  /** The earlier lead of the same number, closed before this one began; null for a first lead. */
  previousLeadId?: string | null
  /** Why the Assistant is not answering on its own (opted_out, send_failed, handed_off_visit, search_failed, auto_reply_off...); null while it is. */
  stoppedReason?: string | null
  /** The WhatsApp alert to the agent: when, how it went (sent, no_agent, agent_opted_out, not_connected, failed) and who. */
  agentAlertAt?: string | null
  agentAlertStatus?: string | null
  agentAlertName?: string | null
  /** When WhatsApp stops allowing a free-form reply (24 hours after the lead last wrote); null when not a WhatsApp lead. */
  windowClosesAt?: string | null
}

/** `today` is the reader's own calendar day (yyyy-mm-dd), so "due today" follows their clock. */
export const getLeads = (today?: string) =>
  getJson<LeadsOverview>(`/api/assistant/leads${today ? `?today=${today}` : ''}`)
export const getTeam = () => getJson<TeamMember[]>('/api/assistant/team')
export const getLead = (id: string) => getJson<Lead>(`/api/assistant/leads/${id}`)
export const createLead = (body: {
  name?: string
  phone?: string
  channel?: LeadChannel
  message?: string
}) => postJson<Lead>('/api/assistant/leads', body)
export const updateLead = (
  id: string,
  body: {
    name: string
    phone: string
    channel: LeadChannel
    note: string
    ownerUserId?: string | null
    followUpOn?: string | null
  },
) => putJson<Lead>(`/api/assistant/leads/${id}`, body)
export const addLeadMessage = (id: string, side: MessageSide, text: string) =>
  postJson<Lead>(`/api/assistant/leads/${id}/messages`, { side, text })
/** Staff pick the agent for a lead whose REF named none; the agent is alerted on WhatsApp. */
export const assignLeadAgent = (id: string, code: string) =>
  postJson<Lead>(`/api/assistant/leads/${id}/agent`, { code })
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

/** Staff answer a WhatsApp lead; the worker sends it and BaytReel stays silent on this chat from then on. */
export const sendWhatsApp = (id: string, text: string) =>
  postJson<Lead>(`/api/assistant/leads/${id}/send`, { text })

export interface OfficeDay {
  day: 'mon' | 'tue' | 'wed' | 'thu' | 'fri' | 'sat' | 'sun'
  open: string | null
  close: string | null
}

export interface AreaRule {
  area: string
  userId: string
}

export interface AssistantSettings {
  greeting: string | null
  signoff: string | null
  replyLanguage: 'auto' | 'ar' | 'en'
  officeHours: OfficeDay[]
  outOfHoursEn: string | null
  outOfHoursAr: string | null
  handoffEn: string | null
  handoffAr: string | null
  autoReply: boolean
  areaRules: AreaRule[]
  roundRobin: boolean
  /** What the Assistant calls itself when a lead asks its name; empty means the default (Nour). */
  assistantName?: string | null
}

export const getSettings = () => getJson<AssistantSettings>('/api/assistant/settings')
export const updateSettings = (body: AssistantSettings) =>
  putJson<AssistantSettings>('/api/assistant/settings', body)

export interface WhatsAppStatus {
  connected: boolean
  phoneNumberId: string | null
  businessAccountId: string | null
  webhookUrl: string | null
  verifyToken: string | null
  webhookVerifiedAt: string | null
  lastInboundAt: string | null
  autoReply: boolean
  /** When Meta last called the webhook, and how it ended (accepted, bad_signature). */
  lastWebhookAt: string | null
  lastWebhookResult: string | null
}

/** What Meta answered when asked about the connection. */
export interface WhatsAppCheck {
  subscribed: boolean | null
  subscribeError: string | null
  numberOk: boolean | null
  numberName: string | null
  numberError: string | null
}

const adminWhatsApp = (agencyId: string) => `/api/admin/agencies/${agencyId}/whatsapp`

/** Platform admin only: the Meta connection of one agency. */
export const checkWhatsApp = (agencyId: string) => postJson<WhatsAppCheck>(`${adminWhatsApp(agencyId)}/check`, {})
export const getWhatsApp = (agencyId: string) => getJson<WhatsAppStatus>(adminWhatsApp(agencyId))
/** A token or secret left empty keeps the saved one. */
export const connectWhatsApp = (
  agencyId: string,
  body: { phoneNumberId: string; businessAccountId: string; accessToken: string; appSecret: string },
) => putJson<WhatsAppStatus>(adminWhatsApp(agencyId), body)
export const disconnectWhatsApp = (agencyId: string) => deleteJson(adminWhatsApp(agencyId))
