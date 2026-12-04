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
  photoUrl?: string | null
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

/** Approves every open confirmed finding of one check; refused if the count changed meanwhile. */
export const bulkApprove = (code: string, expectedCount: number) =>
  postJson<BulkApproveResult>('/api/fix/bulk-approve', { code, expectedCount })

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
}

export interface ExportsOverview {
  /** Approved and edited fixes no export carried yet. */
  waiting: number
  items: FixExport[]
}

export const getExports = () => getJson<ExportsOverview>('/api/fix/exports')

export const createExport = (language: string) =>
  postJson<FixExport>('/api/fix/exports', { language })

export const getExportDownload = (id: string) =>
  getJson<{ url: string; fileName: string }>(`/api/fix/exports/${id}/download`)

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
