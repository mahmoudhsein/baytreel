import { deleteJson, getJson, postJson, putJson } from './client'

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
  /** Needs a person but its REF named no listed agent: staff pick one. */
  needsAgent?: boolean
  /** For searching the list: the lead's phone, the REFs of its matched properties and the areas involved. */
  phone?: string | null
  refs?: string[]
  areas?: string[]
}

export interface LeadsOverview {
  counts: { new: number; waiting: number; closed: number }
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
  ownerAgentCode?: string | null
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
  /** Why the Assistant is not answering on its own (opted_out, send_failed, handed_off_visit, search_failed...); null while it is. */
  stoppedReason?: string | null
  /** The WhatsApp alert to the agent: when, how it went (sent, no_agent, agent_opted_out, not_connected, failed) and who. */
  agentAlertAt?: string | null
  agentAlertStatus?: string | null
  agentAlertName?: string | null
  /** Why the lead was handed to a person: visit, person, negotiation, staff or other. */
  handOffReason?: string | null
  /** When WhatsApp stops allowing a free-form reply (24 hours after the lead last wrote); null when not a WhatsApp lead. */
  windowClosesAt?: string | null
  /** Staff confirmed the customer agreed to WhatsApp messages (asked once, with the first message). */
  whatsAppConsent?: boolean
}

export const getLeads = () => getJson<LeadsOverview>('/api/assistant/leads')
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
  },
) => putJson<Lead>(`/api/assistant/leads/${id}`, body)
export const addLeadMessage = (id: string, side: MessageSide, text: string) =>
  postJson<Lead>(`/api/assistant/leads/${id}/messages`, { side, text })
/** Staff send a lead to a consultant by hand (again to re-route); they become its owner and are alerted on WhatsApp. */
export const assignLeadAgent = (id: string, code: string, note?: string) =>
  postJson<Lead>(`/api/assistant/leads/${id}/agent`, { code, note: note || null })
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

/** Staff answer a WhatsApp lead; the worker sends it and BaytReel stays silent on this chat from then on. */
export const sendWhatsApp = (id: string, text: string, consent?: boolean) =>
  postJson<Lead>(`/api/assistant/leads/${id}/send`, consent ? { text, consent } : { text })

export interface AreaRule {
  area: string
  userId: string
}

export interface AssistantSettings {
  greeting: string | null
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
  /** When Meta last called the webhook, and how it ended (accepted, bad_signature). */
  lastWebhookAt: string | null
  lastWebhookResult: string | null
}

/** One line of the connection test; `reason` is a code the panel translates, `detail` is Meta's own words. */
export interface WhatsAppCheckItem {
  status: 'pass' | 'fail' | 'skipped'
  reason: string | null
  detail: string | null
}

/** The connection test: the access token, the phone number ID and the webhook, each on its own. */
export interface WhatsAppCheck {
  token: WhatsAppCheckItem
  number: WhatsAppCheckItem
  webhook: WhatsAppCheckItem
  numberName: string | null
}

/** What agency staff see: WhatsApp works or it does not. */
export const getWhatsAppStatus = () => getJson<{ connected: boolean }>('/api/assistant/whatsapp/status')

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

/** A platform admin's WhatsApp connection through Zernio for one agency. */
export interface ZernioStatus {
  connected: boolean
  zernioAccountId: string | null
  phoneNumber: string | null
  /** The server has Zernio's API key / webhook secret (never shown). */
  apiConfigured: boolean
  webhookConfigured: boolean
  /** The one address Zernio is told to call for every agency. */
  webhookUrl: string
  lastInboundAt: string | null
  lastWebhookAt: string | null
  lastWebhookResult: string | null
  /** When BaytReel last tried to send through Zernio, and how it ended: `sent`, or `failed:<status>:<Zernio error code>`. */
  lastSendAt: string | null
  lastSendResult: string | null
  /** The field names of the last message Zernio delivered (never values). */
  lastPayloadShape: string | null
  /** The newest WhatsApp lead: how its search went and what became of the automatic reply. */
  lastLead: {
    at: string
    searchState: 'none' | 'searching' | 'done' | 'failed'
    searchError: string | null
    reply: 'none' | 'pending' | 'sent' | 'failed'
    replyError: string | null
    /** Flags that stop BaytReel answering on its own: opted_out, handed_off:<reason>, pending. */
    why: string | null
  } | null
}

const adminZernio = (agencyId: string) => `/api/admin/agencies/${agencyId}/zernio`

export const getZernio = (agencyId: string) => getJson<ZernioStatus>(adminZernio(agencyId))
export const connectZernio = (agencyId: string, body: { zernioAccountId: string; phoneNumber: string }) =>
  putJson<ZernioStatus>(adminZernio(agencyId), body)
export const disconnectZernio = (agencyId: string) => deleteJson(adminZernio(agencyId))
/** Starts Zernio's WhatsApp connection (the number keeps working in the WhatsApp Business app); open the returned address. */
export const zernioConnectLink = (agencyId: string, redirectUrl: string) =>
  postJson<{ authUrl: string }>(`${adminZernio(agencyId)}/connect-link`, { redirectUrl })

/** What agency staff see of their own WhatsApp connection through Zernio. */
export interface StaffZernioStatus {
  connected: boolean
  phoneNumber: string | null
  /** The server can start Zernio's connect page; without it the Connect button is hidden. */
  canConnect: boolean
}

export const getZernioStatus = () => getJson<StaffZernioStatus>('/api/assistant/zernio/status')
/** The agency starts connecting its own number; open the returned address (Zernio's page), which returns to `redirectUrl`. */
export const startZernioConnect = (redirectUrl: string) =>
  postJson<{ authUrl: string }>('/api/assistant/zernio/connect-link', { redirectUrl })
/** Saves what Zernio returned after the connect page; `state` is the `zernioState` of the return address. */
export const finishZernioConnect = (body: { state: string; zernioAccountId: string; phoneNumber: string | null }) =>
  postJson<StaffZernioStatus>('/api/assistant/zernio/connect', body)
export const disconnectZernioOwn = () => deleteJson('/api/assistant/zernio')
