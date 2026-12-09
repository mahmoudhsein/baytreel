import { deleteJson, getJson, postJson, putJson } from './client'
import type { FindingKind, FindingSeverity } from './listings'

/** A listing with open findings, for the review queue. */
export interface QueueItem {
  listingId: string
  ref: string | null
  title: string | null
  openFindings: number
  serious: number
  missing: number
  polish: number
  photoUrl?: string | null
  /** The AI review has read this listing. */
  aiReviewed?: boolean
  /** The agent named in the REF, when the agency's REF pattern names agents. */
  agent?: string | null
  /** Who on the team reviews it; null when nobody does. */
  assignedToUserId?: string | null
  assignedToName?: string | null
}

/** An agent named in REFs and how many queued listings are theirs; null for REFs that name none. */
export interface QueueAgent {
  agent: string | null
  listings: number
}

export interface QueuePage {
  items: QueueItem[]
  total: number
  page: number
  pageSize: number
  /** Empty when REFs name no agent; ignores the agent filter, so every choice stays listed. */
  agents?: QueueAgent[]
  /** Everyone else with a listing open in the review now. */
  reviewing?: TeamMember[]
}

/** The `agent` filter value for listings whose REF names no agent. */
export const NO_AGENT = '_none'

export interface QueueQuery {
  kind?: FindingKind
  severity?: FindingSeverity
  code?: string
  aiReviewed?: boolean
  agent?: string
  /** 'me' assigned to the reader, 'none' assigned to nobody. */
  assigned?: 'me' | 'none'
  page?: number
}

export type ProposalStatus = 'approved' | 'edited' | 'rejected'

/** A reviewer's decision on one finding. Nothing changes the listing; the export carries it. */
export interface Proposal {
  id: string
  findingId: string
  listingId: string
  field: string | null
  oldValue: string | null
  newValue: string | null
  status: ProposalStatus
  reason: string | null
  decidedByUserId: string
  decidedByName: string | null
  decidedAt: string
  /** An export carried it to the agency; it can no longer be undone. */
  exported: boolean
}

export type DecisionAction = 'approve' | 'edit' | 'reject'

export function getQueue(query: QueueQuery = {}) {
  const params = new URLSearchParams()
  for (const [key, value] of Object.entries(query)) {
    if (value !== undefined && value !== '') params.set(key, String(value))
  }
  const qs = params.toString()
  return getJson<QueuePage>(`/api/fix/queue${qs ? `?${qs}` : ''}`)
}

export const getProposals = (listingId: string) =>
  getJson<Proposal[]>(`/api/fix/listings/${listingId}/proposals`)

export const decide = (
  findingId: string,
  decision: { action: DecisionAction; value?: string; reason?: string },
) => postJson<Proposal>(`/api/fix/findings/${findingId}/decision`, decision)

export const undoDecision = (findingId: string) =>
  deleteJson(`/api/fix/findings/${findingId}/decision`)

export interface BulkApproveResult {
  batchId: string
  approved: number
}

/**
 * Approves every open finding of one check and kind that bulk approval allows (confirmed rule findings; likely ones
 * with a suggestion once a sample was approved one by one); refused if the count changed meanwhile.
 */
export const bulkApprove = (code: string, expectedCount: number, kind: FindingKind = 'confirmed') =>
  postJson<BulkApproveResult>('/api/fix/bulk-approve', { code, expectedCount, kind })

export const undoBulk = (batchId: string) => deleteJson(`/api/fix/bulk/${batchId}`)

export type ExportStatus = 'pending' | 'ready' | 'failed'

/** A file of approved fixes for the agency to apply on its website or CRM. */
export interface FixExport {
  id: string
  status: ExportStatus
  language: string
  rows: number
  requestedByName: string | null
  requestedAt: string
  completedAt: string | null
  format?: ExportFormat
  /** One file per agent, in a zip. */
  byAgent?: boolean
  /** Fixes of this export the last sync found live on the site. */
  live?: number
}

export type ExportFormat = 'xlsx' | 'csv'

export interface ExportsOverview {
  /** Approved and edited fixes no export carried yet. */
  waiting: number
  items: FixExport[]
  /** The agency's REF pattern names agents, so an export can be split per agent. */
  agentsInRefs?: boolean
}

export const getExports = () => getJson<ExportsOverview>('/api/fix/exports')

/** One approved fix the next export will carry. */
export interface PendingFix {
  findingId: string
  listingId: string
  ref: string | null
  title: string | null
  field: string | null
  oldValue: string | null
  newValue: string | null
  checkCode: string
  status: 'approved' | 'edited'
  reason: string | null
}

export interface PendingFixes {
  total: number
  items: PendingFix[]
}

export const getPendingExport = () => getJson<PendingFixes>('/api/fix/exports/pending')

export const createExport = (language: string, format: ExportFormat = 'csv', byAgent = false) =>
  postJson<FixExport>('/api/fix/exports', { language, format, byAgent })

export const getExportDownload = (id: string) =>
  getJson<{ url: string; fileName: string }>(`/api/fix/exports/${id}/download`)

/** One listing of a near-duplicate group, with what a reviewer compares. */
export interface DuplicateListing {
  id: string
  findingId: string
  ref: string | null
  title: string | null
  description: string | null
  priceAmount: number | null
  priceCurrency: string | null
  pricePeriod: 'total' | 'monthly' | 'yearly' | null
  location: string | null
  category: string | null
  attributes: Record<string, unknown>
  photoUrls: string[]
  link: string | null
  firstSeenAt: string
  lastSeenAt: string
}

export type DuplicateStatus = 'open' | 'kept' | 'not_duplicates'

/** Listings that look like the same item; why: "facts", "photos", "text". */
export interface DuplicateGroup {
  key: string
  reasons: string[]
  status: DuplicateStatus
  keptListingId: string | null
  /** A removal went to the agency in an export; the decision is final. */
  exported: boolean
  listings: DuplicateListing[]
}

/** Groups still waiting for a decision. */
export const getDuplicates = () => getJson<DuplicateGroup[]>('/api/fix/duplicates')

export const getDuplicateGroup = (key: string) =>
  getJson<DuplicateGroup>(`/api/fix/duplicates/${encodeURIComponent(key)}`)

/** Keep one listing (the others get a proposal to take them down) or say they differ. */
export const decideDuplicates = (
  key: string,
  decision: { action: 'keep'; keep: string } | { action: 'not_duplicates' },
) => postJson<DuplicateGroup>(`/api/fix/duplicates/${encodeURIComponent(key)}/decision`, decision)

export const undoDuplicates = (key: string) =>
  deleteJson(`/api/fix/duplicates/${encodeURIComponent(key)}/decision`)

export type AiReviewStatus = 'queued' | 'submitted' | 'done' | 'failed'

/** One AI review of the agency's listings: sent as a batch, collected when the AI has answered. */
export interface AiReviewRun {
  id: string
  status: AiReviewStatus
  limit: number | null
  listings: number
  unchanged: number
  raised: number
  failed: number
  error: string | null
  requestedByName: string | null
  requestedAt: string
  submittedAt: string | null
  completedAt: string | null
}

export const getAiReview = () => getJson<{ latest: AiReviewRun | null }>('/api/fix/ai-review')

export const startAiReview = (limit: number | null) =>
  postJson<AiReviewRun>('/api/fix/ai-review', { limit })

export type BulkMode = 'allowed' | 'after_sample' | 'never'

/** Whether a group can be approved at once, and for a likely check how far its one-by-one sample is. */
export interface GroupBulk {
  mode: BulkMode
  unlocked: boolean
  count: number
  sampleDecided: number
  sampleApproved: number
  sampleNeeded: number
}

/** One real finding from the agency's listings, shown as the group's before and after. */
export interface GroupExample {
  findingId: string
  listingId: string
  listingRef: string | null
  listingTitle: string | null
  photoUrl: string | null
  field: string | null
  currentValue: string | null
  suggestedValue: string | null
  params: Record<string, string>
}

/** Open findings of one check and kind. */
export interface IssueGroup {
  checkCode: string
  kind: FindingKind
  severity: FindingSeverity
  count: number
  listings: number
  example: GroupExample
  bulk: GroupBulk
}

export interface FixOverview {
  totals: {
    listingsChecked: number
    listingsFine: number
    listingsWithIssues: number
    openChanges: number
  }
  progress: {
    handled: number
    total: number
    approved: number
    edited: number
    rejected: number
    exported: number
  }
  kinds: { kind: FindingKind; count: number; groups: number }[]
  groups: IssueGroup[]
  verification: VerificationSummary
}

export const getOverview = () => getJson<FixOverview>('/api/fix/overview')

/** A decision on one finding, or a bulk approval as one line (batchId and count). */
export interface RecentDecision {
  findingId: string | null
  batchId: string | null
  listingId: string | null
  listingRef: string | null
  checkCode: string | null
  status: ProposalStatus
  count: number
  newValue: string | null
  decidedByName: string | null
  decidedAt: string
  exported: boolean
}

export const getRecentDecisions = (limit = 20) =>
  getJson<RecentDecision[]>(`/api/fix/decisions?limit=${limit}`)

/**
 * Exported fixes against what the agency's site shows, as the last sync read it (architecture §5,
 * step 6). notCheckedYet were exported after that sync.
 */
export interface VerificationSummary {
  exported: number
  live: number
  notLive: number
  cannotCheck: number
  notCheckedYet: number
  checkedAt: string | null
}

export type LiveCheck = 'live' | 'not_live' | 'cannot_check'

/** One exported fix; currentValue is what the listing shows now. */
export interface VerifiedFix {
  findingId: string
  listingId: string
  listingRef: string | null
  listingUrl: string | null
  checkCode: string | null
  field: string | null
  oldValue: string | null
  newValue: string | null
  currentValue: string | null
  liveCheck: LiveCheck | null
  exportedAt: string
  appliedAt: string | null
}

export interface VerificationList {
  summary: VerificationSummary
  items: VerifiedFix[]
}

export const getVerification = (status: LiveCheck = 'not_live', limit = 100) =>
  getJson<VerificationList>(`/api/fix/verification?status=${status}&limit=${limit}`)

/** The cleanup in numbers: found → fixed or kept → exported → live (architecture §5, step 6). */
export interface ReportTotals {
  listingsChecked: number
  listingsWithFindings: number
  found: number
  open: number
  fixed: number
  kept: number
  removals: number
  exported: number
  live: number
}

export interface ReportCheck {
  checkCode: string
  kind: FindingKind
  found: number
  open: number
  fixed: number
  kept: number
  exported: number
  live: number
}

export interface ReportExample {
  listingRef: string | null
  checkCode: string
  field: string
  before: string | null
  after: string | null
  live: boolean
}

export interface FixReport {
  generatedAt: string
  firstDecisionAt: string | null
  lastExportAt: string | null
  totals: ReportTotals
  checks: ReportCheck[]
  examples: ReportExample[]
}

export const getReport = () => getJson<FixReport>('/api/fix/report')

/** A team comment on a listing under review; canDelete when the reader wrote it or manages the agency. */
export interface ListingComment {
  id: string
  listingId: string
  body: string
  authorUserId: string
  authorName: string | null
  createdAt: string
  canDelete: boolean
}

export const getComments = (listingId: string) =>
  getJson<ListingComment[]>(`/api/fix/listings/${listingId}/comments`)

export const addComment = (listingId: string, body: string) =>
  postJson<ListingComment>(`/api/fix/listings/${listingId}/comments`, { body })

export const deleteComment = (id: string) => deleteJson(`/api/fix/comments/${id}`)

export interface TeamMember {
  userId: string
  name: string | null
}

/**
 * Who reviews a listing. `candidates` is who the reader may give it to: every agent and up for
 * managers, only themselves for agents, nobody for viewers.
 */
export interface ListingAssignment {
  listingId: string
  assignedToUserId: string | null
  assignedToName: string | null
  assignedByName: string | null
  assignedAt: string | null
  /** Others who have this listing open now. */
  reviewing: TeamMember[]
  candidates: TeamMember[]
}

export const getAssignment = (listingId: string) =>
  getJson<ListingAssignment>(`/api/fix/listings/${listingId}/assignment`)

export const assignListing = (listingId: string, userId: string | null) =>
  putJson<ListingAssignment>(`/api/fix/listings/${listingId}/assignment`, { userId })

/** Says the reader has this listing open; answers who else has. */
export const sendPresence = (listingId: string) =>
  postJson<TeamMember[]>(`/api/fix/listings/${listingId}/presence`, {})

export type EngagementStatus = 'agreed' | 'closed' | 'cancelled'
export type EngagementStage = 'run' | 'review' | 'export' | 'verify' | 'report'
export type StageState = 'done' | 'now' | 'todo'

/**
 * A Fix cleanup the agency agreed to. Prices and notes are null for agency users (only a support view gets them); the
 * closing report is the summary report as it stood when the cleanup closed.
 */
export interface FixEngagement {
  id: string
  status: EngagementStatus
  scope: string
  listings: number
  quotedPriceUsd: number | null
  agreedPriceUsd: number | null
  includesReRun: boolean
  notes: string | null
  createdAt: string
  closedAt: string | null
  stages: { stage: EngagementStage; state: StageState }[]
  closingReport: FixReport | null
}

export const getEngagement = () => getJson<{ current: FixEngagement | null }>('/api/fix/engagement')

/** One price band's share of a quote. */
export interface QuoteLine {
  from: number
  upTo: number | null
  listings: number
  perListingUsd: number
  usd: number
}

export interface FixQuote {
  listings: number
  lines: QuoteLine[]
  subtotalUsd: number
  minimumUsd: number
  priceUsd: number
}

/** What a platform admin sees to quote and run an agency's cleanup. */
export interface AdminFix {
  activeListings: number
  lastCompleteSyncAt: string | null
  quote: FixQuote
  current: FixEngagement | null
  past: FixEngagement[]
}

export interface EngagementInput {
  scope: string
  agreedPriceUsd: number | null
  includesReRun: boolean
  notes?: string
}

const adminFix = (agencyId: string) => `/api/admin/agencies/${agencyId}/fix`

export const getAdminFix = (agencyId: string) => getJson<AdminFix>(adminFix(agencyId))

export const createEngagement = (agencyId: string, input: EngagementInput) =>
  postJson<AdminFix>(`${adminFix(agencyId)}/engagements`, input)

export const updateEngagement = (agencyId: string, id: string, input: EngagementInput) =>
  putJson<AdminFix>(`${adminFix(agencyId)}/engagements/${id}`, input)

export const closeEngagement = (agencyId: string, id: string, cancel = false) =>
  postJson<AdminFix>(`${adminFix(agencyId)}/engagements/${id}/close`, { cancel })
