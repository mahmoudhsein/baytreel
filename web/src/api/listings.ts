import { getJson, request } from './client'

export type ListingStatus = 'draft' | 'active' | 'possibly_removed' | 'removed'
export type FindingKind = 'confirmed' | 'likely' | 'verify'
export type FindingSeverity = 'serious' | 'missing' | 'polish'

export interface ListingSummary {
  id: string
  ref: string | null
  status: ListingStatus
  dealType: string | null
  category: string | null
  title: string | null
  priceAmount: number | null
  priceCurrency: string | null
  location: string | null
  lastSeenAt: string
  openFindings: number
  /** The first photo, shown as a thumbnail. */
  photoUrl?: string | null
}

export interface ListingPage {
  items: ListingSummary[]
  total: number
  page: number
  pageSize: number
}

export interface ListingSourceLink {
  sourceId: string
  sourceName: string
  kind: 'website' | 'file' | 'api' | 'manual'
  /** The agency's own page for the listing, when the source has one. */
  url: string | null
  lastSeenAt: string
}

export interface ListingDetail {
  id: string
  vertical: string
  ref: string | null
  status: ListingStatus
  dealType: string | null
  category: string | null
  title: string | null
  description: string | null
  priceAmount: number | null
  priceCurrency: string | null
  pricePeriod: 'total' | 'monthly' | 'yearly' | null
  location: string | null
  attributes: Record<string, string | number | boolean | null>
  photoUrls: string[]
  sources: ListingSourceLink[]
  firstSeenAt: string
  lastSeenAt: string
  updatedAt: string
}

export interface ListingVersion {
  id: string
  changedAt: string
  actorType: 'sync' | 'import' | 'staff' | 'ai_draft_approved'
  actorUserId: string | null
  sourceId: string | null
  changedFields: string[]
  before: Record<string, unknown> | null
  after: Record<string, unknown>
}

export interface Finding {
  id: string
  listingId: string
  listingRef: string | null
  listingTitle: string | null
  checkCode: string
  checkVersion: number
  kind: FindingKind
  severity: FindingSeverity
  source: 'rule' | 'ai'
  field: string | null
  currentValue: string | null
  suggestedValue: string | null
  params: Record<string, string>
  confidence: number | null
  status: string
  createdAt: string
}

export interface FindingSummary {
  counts: { checkCode: string; kind: FindingKind; severity: FindingSeverity; count: number }[]
  listings: number
}

export interface ListingQuery {
  page?: number
  /** One search box: REF, title or area. */
  q?: string
  status?: ListingStatus
  dealType?: string
  hasFindings?: boolean
  /** Listings the most recent sync added or changed. */
  changedInLastSync?: boolean
}

export function listListings(query: ListingQuery = {}) {
  const params = new URLSearchParams()
  for (const [key, value] of Object.entries(query)) {
    if (value !== undefined && value !== '') params.set(key, String(value))
  }
  const qs = params.toString()
  return getJson<ListingPage>(`/api/listings${qs ? `?${qs}` : ''}`)
}

export const getListing = (id: string) => getJson<ListingDetail>(`/api/listings/${id}`)

export const getListingVersions = (id: string) =>
  getJson<ListingVersion[]>(`/api/listings/${id}/versions`)

/** Open findings, or every finding (decided and resolved ones too) with `all`. */
export const getListingFindings = (id: string, all = false) =>
  getJson<Finding[]>(`/api/listings/${id}/findings${all ? '?status=all' : ''}`)

export const getFindingSummary = () => getJson<FindingSummary>('/api/findings/summary')

export interface FindingPage {
  items: Finding[]
  total: number
  page: number
  pageSize: number
}

/** Open findings of one check and kind, across the agency's listings (the issue-group review). */
export const getOpenFindings = (code: string, kind: FindingKind, page = 1) =>
  getJson<FindingPage>(
    `/api/findings?status=open&code=${encodeURIComponent(code)}&kind=${encodeURIComponent(kind)}&page=${page}&pageSize=100`,
  )

/** A source the agency's own users may sync: its health as the API reports it (agency view). */
export interface AgencySource {
  id: string
  name: string
  kind: string
  enabled: boolean
  /** The platform admin recorded that the agency agreed to have this source read. */
  permissionOnFile: boolean
  fileUploadedAt?: string | null
  /** A sync of this source is queued or running. */
  syncing?: boolean
}

export const listAgencySources = () => getJson<AgencySource[]>('/api/sources')

export async function syncAgencySource(sourceId: string): Promise<void> {
  await request(`/api/sources/${sourceId}/sync`, { method: 'POST' })
}
