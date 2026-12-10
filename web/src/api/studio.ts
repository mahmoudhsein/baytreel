import { getJson } from './client'

export type DraftStatus = 'to_review' | 'held' | 'approved' | 'exported'

/** One draft in the Studio inbox. */
export interface DraftSummary {
  id: string
  title: string
  from: string
  status: DraftStatus
  receivedAt: string
}

export interface DraftsOverview {
  /** Where agents forward listings; null while the agency has no inbox address yet. */
  inboxAddress: string | null
  counts: { toReview: number; held: number; approved: number; exported: number }
  items: DraftSummary[]
}

export const getDrafts = () => getJson<DraftsOverview>('/api/studio/drafts')
