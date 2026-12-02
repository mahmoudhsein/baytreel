import { deleteJson, getJson, postJson } from './client'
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
}

export interface QueuePage {
  items: QueueItem[]
  total: number
  page: number
  pageSize: number
}

export interface QueueQuery {
  kind?: FindingKind
  severity?: FindingSeverity
  code?: string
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

/** Approves every open confirmed finding of one check; refused if the count changed meanwhile. */
export const bulkApprove = (code: string, expectedCount: number) =>
  postJson<BulkApproveResult>('/api/fix/bulk-approve', { code, expectedCount })

export const undoBulk = (batchId: string) => deleteJson(`/api/fix/bulk/${batchId}`)
