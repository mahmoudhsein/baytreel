import { ApiError, deleteJson, getJson, postJson, putJson } from './client'

export type DraftStatus = 'to_review' | 'held' | 'ready' | 'exported'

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
  counts: { toReview: number; held: number; ready: number; exported: number }
  items: DraftSummary[]
}

export const removeDraft = (id: string) => deleteJson(`/api/studio/drafts/${id}`)
export const getDrafts = () => getJson<DraftsOverview>('/api/studio/drafts')

export interface DraftPhoto {
  id: string
  status: 'ready'
  url: string
}

export type DraftState = 'writing' | 'to_review' | 'held' | 'ready' | 'rejected'

/** A draft listing written from a note; facts the note doesn't state are null. */
export interface Draft {
  id: string
  source: string
  /** For an email: the address it came from. */
  senderEmail: string | null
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
  /** Required facts still empty (deal_type, category, location, price_amount); Create listing waits for them. */
  missing: string[]
  /** The note couldn't be read automatically; the fields are for staff to fill in. */
  writerFailed: boolean
  /** Why the note wasn't read automatically: speech_not_configured, speech_unavailable, speech_rejected, no_text, budget_exceeded... */
  writerError: string | null
  /** What the service answered when reading failed; for support, shown under "details". */
  writerDetail: string | null
  /** What was said in the voice note, as text. */
  transcript: string | null
  voiceNote: { id: string; url: string } | null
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

export const createDraft = (note: string, photoIds: string[] = [], voiceNoteId?: string) =>
  postJson<Draft>('/api/studio/drafts', { note, photoIds, voiceNoteId })
export const getDraft = (id: string) => getJson<Draft>(`/api/studio/drafts/${id}`)
export const updateDraft = (id: string, edit: DraftEdit) =>
  putJson<Draft>(`/api/studio/drafts/${id}`, edit)

/** Something the checks noticed on a draft; `field` is the listing field it is about ("price_amount", "attributes.bedrooms"). */
export interface CheckWarning {
  checkCode: string
  kind: 'confirmed' | 'likely' | 'verify'
  field: string | null
  currentValue: string | null
  suggestedValue: string | null
  params: Record<string, string>
}

/** A listing already in the agency's list that looks like the draft. */
export interface DuplicateListing {
  listingId: string
  ref: string | null
  title: string | null
}

export interface CreateListingResult {
  draft: Draft
  warnings: CheckWarning[]
  duplicates: DuplicateListing[]
}

/** Checks the draft and marks it ready; only missing required facts refuse it, anything else comes back as warnings. */
export const createListing = (id: string) =>
  postJson<CreateListingResult>(`/api/studio/drafts/${id}/create-listing`, {})
export const releaseDraft = (id: string) => postJson<Draft>(`/api/studio/drafts/${id}/release`, {})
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

export interface VoiceNote {
  id: string
  url: string
}

/** Browsers and phones name the same formats differently; the API knows these five. */
function audioType(type: string): string {
  const base = type.split(';')[0]!.trim().toLowerCase()
  if (['audio/x-m4a', 'audio/m4a', 'audio/aac', 'audio/x-aac'].includes(base)) return 'audio/mp4'
  if (['audio/x-wav', 'audio/wave', 'audio/vnd.wave'].includes(base)) return 'audio/wav'
  if (base === 'audio/mp3') return 'audio/mpeg'
  return base
}

/** Sends a recording (or an audio file) the same way as a photo: straight to storage, then confirmed. */
export async function uploadVoiceNote(audio: Blob): Promise<VoiceNote> {
  const type = audioType(audio.type)
  const start = await postJson<{ id: string; uploadUrl: string; contentType: string }>(
    '/api/studio/voice-notes',
    { contentType: type, sizeBytes: audio.size },
  )
  const put = await fetch(start.uploadUrl, {
    method: 'PUT',
    headers: { 'Content-Type': start.contentType },
    body: audio,
  })
  if (!put.ok) throw new ApiError(put.status, { errorCode: 'voice_not_uploaded' })
  return postJson<VoiceNote>(`/api/studio/voice-notes/${start.id}/complete`, {})
}

export const removeVoiceNote = (id: string) => deleteJson(`/api/studio/voice-notes/${id}`)

/** A listing a post can be made for: an approved draft. */
export interface PostableListing {
  id: string
  title: string
  cover: string | null
  approvedAt: string
}

export interface PostSummary {
  id: string
  draftId: string | null
  listingId: string | null
  title: string
  status: 'writing' | 'ready'
  cover: string | null
  createdAt: string
  formats: PostFormat[]
  languages: Array<'en' | 'ar'>
  publications?: Array<{ platform: SocialPlatform; status: 'publishing' | 'published' | 'failed' }>
}

export interface PostsOverview {
  listings: PostableListing[]
  posts: PostSummary[]
}

/** What the branded frame on the cover shows. */
export interface PostFrame {
  agencyNameEn: string | null
  agencyNameAr: string | null
  title: string | null
  location: string | null
  priceAmount: number | null
  dealType: string | null
  primaryColor: string | null
  pricePeriod?: 'total' | 'monthly' | 'yearly' | null
}

export type PostFormat = 'instagram_post' | 'instagram_story' | 'facebook_post'
export const POST_FORMATS: PostFormat[] = ['instagram_post', 'instagram_story', 'facebook_post']

/** A social post for an approved listing; the texts are for staff to edit, copy and post. */
export interface Post {
  id: string
  draftId: string | null
  listingId: string | null
  status: 'writing' | 'ready'
  /** The formats that were asked for. */
  formats: PostFormat[]
  /** The Instagram post caption. */
  captionEn: string | null
  captionAr: string | null
  /** The few words printed on the Instagram story image. */
  storyEn: string | null
  storyAr: string | null
  /** The Facebook post text. */
  facebookEn: string | null
  facebookAr: string | null
  coverPhotoId: string | null
  photos: DraftPhoto[]
  frame: PostFrame
  /** The captions couldn't be written automatically; staff write them. */
  writerFailed: boolean
  writerError: string | null
  writerDetail: string | null
  createdAt: string
  updatedAt: string
}

export interface PostEdit {
  captionEn: string | null
  captionAr: string | null
  storyEn: string | null
  storyAr: string | null
  facebookEn: string | null
  facebookAr: string | null
  coverPhotoId: string | null
  formats?: PostFormat[]
}

export const getPosts = () => getJson<PostsOverview>('/api/studio/posts')
/** A post is made for an approved draft or for a synced listing; give one of the two. */
export const createPost = (source: { draftId?: string; listingId?: string }, formats: PostFormat[], coverPhotoId?: string) =>
  postJson<Post>('/api/studio/posts', { ...source, formats, coverPhotoId })

/** A synced listing that a post can be made for; listings without photos are never returned. */
export interface PostableSyncedListing {
  id: string
  title: string
  ref: string | null
  location: string | null
  cover: string | null
  category?: string | null
  dealType?: string | null
  priceAmount?: number | null
  priceCurrency?: string | null
  pricePeriod?: 'total' | 'monthly' | 'yearly' | null
}
export const getPostListings = (search?: string) =>
  getJson<PostableSyncedListing[]>(`/api/studio/posts/listings${search?.trim() ? `?search=${encodeURIComponent(search.trim())}` : ''}`)
export const getPost = (id: string) => getJson<Post>(`/api/studio/posts/${id}`)
export const updatePost = (id: string, edit: PostEdit) =>
  putJson<Post>(`/api/studio/posts/${id}`, edit)
export const removePost = (id: string) => deleteJson(`/api/studio/posts/${id}`)
export const rewritePost = (id: string) => postJson<Post>(`/api/studio/posts/${id}/rewrite`, {})

/** One planned frame of a reel; the browser makes the video from the plan. */
export interface ReelFrame {
  photoId: string
  url: string
  textEn: string
  textAr: string
  seconds: number
}

export interface Reel {
  frames: ReelFrame[]
  totalSeconds: number
}

export const getReel = (postId: string) => getJson<Reel>(`/api/studio/posts/${postId}/reel`)

export type SocialPlatform = 'facebook' | 'instagram'

/** A Facebook Page or Instagram account the agency connected for sharing posts. */
export interface SocialAccount {
  id: string
  platform: SocialPlatform
  name: string | null
  username: string | null
  /** The connection broke (a token expired or access was removed): connect it again. */
  needsReconnect: boolean
  connectedAt: string
}

export interface SocialStatus {
  /** The server can start a connection (Zernio's key and the web address are set). */
  canConnect: boolean
  accounts: SocialAccount[]
}

export const getSocialStatus = () => getJson<SocialStatus>('/api/studio/social/status')
/** Reads the pages in the agency's Zernio profile; called when the person is back from Zernio's connect page. */
export const syncSocial = () => postJson<SocialStatus>('/api/studio/social/sync', {})
/** Starts the Facebook or Instagram login; the person is sent to `authUrl` and comes back to `redirectUrl`. */
export const startSocialConnect = (platform: SocialPlatform, redirectUrl: string) =>
  postJson<{ authUrl: string }>('/api/studio/social/connect-link', { platform, redirectUrl })
export const disconnectSocialAccount = (id: string) => deleteJson(`/api/studio/social/accounts/${id}`)

export type PublicationState = 'queued' | 'publishing' | 'published' | 'failed' | 'cancelled'

/** One post shared to one page. `error` is a short code; `errorDetail` is what Zernio or the platform said. */
export interface Publication {
  id: string
  postId: string
  platform: SocialPlatform
  accountName: string | null
  accountId?: string | null
  status: PublicationState
  publishedUrl: string | null
  error: string | null
  errorDetail: string | null
  createdAt: string
  publishedAt: string | null
}

export interface ShareTarget {
  accountId: string
  caption: string
  imageIds: string[]
}

/** Sends one JPEG the browser drew straight to storage (the API never handles the bytes) and returns its id. */
export async function uploadShareImage(postId: string, image: Blob): Promise<string> {
  const start = await postJson<{ id: string; uploadUrl: string; contentType: string }>(
    '/api/studio/social/images',
    { postId, sizeBytes: image.size },
  )
  const put = await fetch(start.uploadUrl, {
    method: 'PUT',
    headers: { 'Content-Type': start.contentType },
    body: image,
  })
  if (!put.ok) throw new ApiError(put.status, { errorCode: 'photo_not_uploaded' })
  return start.id
}

export const publishPost = (postId: string, targets: ShareTarget[]) =>
  postJson<Publication[]>(`/api/studio/social/posts/${postId}/publish`, { targets })
export const getPublications = (postId: string) =>
  getJson<Publication[]>(`/api/studio/social/posts/${postId}/publications`)
/** Asks how a post ended, for when the result is late. */
export const refreshPublication = (id: string) =>
  postJson<Publication>(`/api/studio/social/publications/${id}/refresh`, {})
