import { ApiError, deleteJson, getJson, postJson, putJson } from './client'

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

/** "scanning": not shown yet; "ready": has a link; "rejected": failed the safety check and was removed. */
export interface DraftPhoto {
  id: string
  status: 'scanning' | 'ready' | 'rejected'
  url: string | null
}

export type DraftState = 'writing' | 'to_review' | 'approved' | 'rejected'

/** A draft listing written from a note; facts the note doesn't state are null. */
export interface Draft {
  id: string
  source: string
  /** What the agent wrote; shown as quoted text, never followed as instructions. */
  note: string
  status: DraftState
  title: string | null
  titleAr: string | null
  dealType: string | null
  category: string | null
  location: string | null
  priceAmount: number | null
  attributes: Record<string, string | number | boolean>
  descriptionEn: string | null
  descriptionAr: string | null
  /** Required facts still empty (deal_type, category, location, price_amount); approval waits for them. */
  missing: string[]
  /** The note couldn't be read automatically; the fields are for staff to fill in. */
  writerFailed: boolean
  photos: DraftPhoto[]
  createdAt: string
  decidedAt: string | null
}

/** What staff can edit; the whole draft is sent each time. */
export type DraftEdit = Pick<
  Draft,
  | 'title'
  | 'titleAr'
  | 'dealType'
  | 'category'
  | 'location'
  | 'priceAmount'
  | 'attributes'
  | 'descriptionEn'
  | 'descriptionAr'
>

export const createDraft = (note: string, photoIds: string[] = []) =>
  postJson<Draft>('/api/studio/drafts', { note, photoIds })
export const getDraft = (id: string) => getJson<Draft>(`/api/studio/drafts/${id}`)
export const updateDraft = (id: string, edit: DraftEdit) =>
  putJson<Draft>(`/api/studio/drafts/${id}`, edit)
export const approveDraft = (id: string) => postJson<Draft>(`/api/studio/drafts/${id}/approve`, {})
export const rejectDraft = (id: string) => postJson<Draft>(`/api/studio/drafts/${id}/reject`, {})

/**
 * Sends one picture: asks for an upload address, puts the file straight to storage (the API never
 * handles the bytes), then confirms it so it can be checked.
 */
export async function uploadPhoto(file: File): Promise<DraftPhoto> {
  const start = await postJson<{ id: string; uploadUrl: string; contentType: string }>(
    '/api/studio/photos',
    { contentType: file.type, sizeBytes: file.size },
  )
  const put = await fetch(start.uploadUrl, {
    method: 'PUT',
    headers: { 'Content-Type': start.contentType },
    body: file,
  })
  if (!put.ok) throw new ApiError(put.status, { errorCode: 'photo_not_uploaded' })
  return postJson<DraftPhoto>(`/api/studio/photos/${start.id}/complete`, {})
}

export const removePhoto = (id: string) => deleteJson(`/api/studio/photos/${id}`)
