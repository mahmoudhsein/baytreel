import type { Impersonation, MemberRole } from './auth'
import { ApiError, deleteJson, getJson, postJson, putJson, request } from './client'

export type Product = 'fix' | 'studio' | 'assistant'
export const PRODUCTS: readonly Product[] = ['fix', 'studio', 'assistant']

export interface AdminAgency {
  id: string
  name: string
  slug: string
  status: 'active' | 'suspended'
  members: number
  products: Product[]
  createdAt: string
  activeListings: number
  openFindings: number
  /** How many users the agency may have; null means no limit. */
  maxUsers?: number | null
  /** The code people type to join the agency when they create their account. */
  signUpCode?: string | null
}

/** One of an agency's users. Everyone is staff; only a platform admin adds or removes them. */
export interface AgencyUser {
  id: string
  userId: string
  email: string | null
  displayName: string | null
  role: MemberRole
  createdAt: string
}

export interface AgencyUsers {
  maxUsers: number | null
  users: AgencyUser[]
}

/** An agency starts with no users: its people create their accounts with its code. */
export interface CreateAgencyInput {
  name: string
  slug: string
  products: Product[]
  maxUsers?: number | null
}

export interface SyncRun {
  id: string
  startedAt: string
  finishedAt: string | null
  status: 'running' | 'complete' | 'incomplete'
  found: number
  created: number
  updated: number
  unchanged: number
  failedPages: number
  mappingProblems: number
  missingFields: Record<string, number>
  incompleteReasons: string[]
  layoutChanged: boolean
  markedPossiblyRemoved: number
  markedRemoved: number
}

export interface SourceHealth {
  id: string
  name: string
  kind: 'website' | 'file' | 'feed'
  enabled: boolean
  permissionOnFile: boolean
  healthy: boolean
  expectedListings: number | null
  lastRun: SyncRun | null
  lastCompleteRunAt: string | null
  /** A file source's current import file, when one was uploaded. */
  fileUploadedAt?: string | null
  /** The current file's name on the uploader's computer (files uploaded before names were kept have none). */
  fileName?: string | null
  /** Testing only: syncs read just the first this-many listings (null reads all). */
  testLimit?: number | null
  /** A sync of this source is queued or running. */
  syncing?: boolean
}

export interface AdminSource {
  agencyId: string
  agencyName: string
  source: SourceHealth
}

export type SourceKind = 'api' | 'website' | 'file'

/** An API source starts with its address and key, a website with its address, a file source with nothing. */
export interface CreateSourceInput {
  kind: SourceKind
  websiteUrl?: string
  apiUrl?: string
  apiKey?: string
  testLimit?: number | null
}

export interface UpdateSourceInput {
  name: string
  testLimit: number | null
}

export type JobStatus = 'queued' | 'running' | 'done' | 'failed' | 'dead'

export interface AdminJob {
  id: string
  agencyId: string | null
  type: string
  status: JobStatus
  attempts: number
  maxAttempts: number
  lastError: string | null
  createdAt: string
  runAfter: string
  finishedAt: string | null
}

export interface AiUsage {
  agencyId: string
  agencyName: string
  calls: number
  failed: number
  refused: number
  costUsd: number
}

export const listAgencies = () => getJson<AdminAgency[]>('/api/admin/agencies')

const usersUrl = (agencyId: string) => `/api/admin/agencies/${agencyId}/users`

export const getAgencyUsers = (agencyId: string) => getJson<AgencyUsers>(usersUrl(agencyId))

/** A temporary password for someone who forgot theirs; their sessions end. Shown once. */
export const resetUserPassword = (agencyId: string, id: string) =>
  postJson<{ temporaryPassword: string }>(`${usersUrl(agencyId)}/${id}/password`, {})

/** Replaces the agency's code; the old one stops working. */
export const newAgencyCode = (agencyId: string) =>
  postJson<{ signUpCode: string }>(`/api/admin/agencies/${agencyId}/code`, {})

export const renameAgencyUser = (agencyId: string, id: string, displayName: string) =>
  putJson<AgencyUser>(`${usersUrl(agencyId)}/${id}`, { displayName })

export const removeAgencyUser = (agencyId: string, id: string) =>
  deleteJson(`${usersUrl(agencyId)}/${id}`)

/** null removes the limit. */
export const setUserLimit = (agencyId: string, maxUsers: number | null) =>
  putJson<AgencyUsers>(`${usersUrl(agencyId)}/limit`, { maxUsers })

export const createAgency = (input: CreateAgencyInput) =>
  postJson<AdminAgency>('/api/admin/agencies', input)

export async function setProduct(
  agencyId: string,
  product: Product,
  enabled: boolean,
): Promise<void> {
  await putJson<void>(`/api/admin/agencies/${agencyId}/products/${product}`, { enabled }, false)
}

export const listSources = () => getJson<AdminSource[]>('/api/admin/sources')

export const createSource = (agencyId: string, input: CreateSourceInput) =>
  postJson<SourceHealth>(`/api/admin/agencies/${agencyId}/sources`, input)

export async function syncSource(sourceId: string): Promise<void> {
  await request(`/api/admin/sources/${sourceId}/sync`, { method: 'POST' })
}

/** Stops a queued or running sync; the run ends as incomplete within seconds. */
export async function stopSync(sourceId: string): Promise<void> {
  await request(`/api/admin/sources/${sourceId}/stop`, { method: 'POST' })
}

export const updateSource = (sourceId: string, input: UpdateSourceInput) =>
  putJson<SourceHealth>(`/api/admin/sources/${sourceId}`, input)

/** Deletes the source with its runs and the listings only it brought in. */
export const deleteSource = (sourceId: string) => deleteJson(`/api/admin/sources/${sourceId}`)

/** Deletes the agency and everything it owns; the server checks the typed name too. */
export const deleteAgency = (agencyId: string, confirmName: string) =>
  deleteJson(`/api/admin/agencies/${agencyId}?confirmName=${encodeURIComponent(confirmName)}`)

export const listJobs = (status: 'failed' | 'dead') =>
  getJson<AdminJob[]>(`/api/admin/jobs?status=${status}`)

export async function retryJob(jobId: string): Promise<void> {
  await request(`/api/admin/jobs/${jobId}/retry`, { method: 'POST' })
}

export interface AiProviderAlert {
  provider: string
  errorCode: 'provider_billing' | 'provider_authentication'
  rejected: number
  lastRejectedAt: string
  lastSuccessfulAt: string | null
}

export const aiProviderAlerts = () => getJson<AiProviderAlert[]>('/api/admin/ai-provider-alerts')

export const aiUsage = () => getJson<AiUsage[]>('/api/admin/ai-usage')

export interface AiCostRow extends AiUsage {
  product: Product | null
  task: string
  provider: string
  model: string
  batch: boolean
  inputTokens: number
  outputTokens: number
  cacheReadTokens: number
  cacheWriteTokens: number
}

export interface ProviderCost {
  provider: string
  amountUsd: number | null
  updatedAt: string | null
}

export interface UsageSignal {
  key: string
  quantity: number
}

export interface CostUsage {
  month: string
  ai: AiCostRow[]
  providers: ProviderCost[]
  signals: UsageSignal[]
}

const costsUrl = '/api/admin/cost-usage'
export const costUsage = (month: string) =>
  getJson<CostUsage>(`${costsUrl}?month=${encodeURIComponent(month)}`)

export const setProviderCost = (month: string, provider: string, amountUsd: number | null) =>
  putJson<ProviderCost>(`${costsUrl}/${encodeURIComponent(month)}/${encodeURIComponent(provider)}`, {
    amountUsd,
  })

/** Opens a read-only, audited support view of an agency; the reason goes to the agency's audit log. */
export const startImpersonation = (agencyId: string, reason: string) =>
  postJson<Impersonation>(`/api/admin/agencies/${agencyId}/impersonation`, { reason })

/** Ends one support view; the admin's other open views stay. */
export async function stopImpersonation(id: string): Promise<void> {
  await request(`/api/admin/impersonation/${id}`, { method: 'DELETE' })
}

interface FileUpload {
  key: string
  uploadUrl: string
  contentType: string
  maxBytes: number
}

/** Thrown before uploading when the file is over the source's size limit. */
export class FileTooLargeError extends Error {}

/**
 * Uploads an import file to a file source: a pre-signed PUT straight to storage (the API never
 * handles the bytes), then the API checks it and keeps it as the source's file. Nothing syncs until
 * Sync now.
 */
export async function uploadSourceFile(sourceId: string, file: File): Promise<void> {
  const upload = await postJson<FileUpload>(`/api/admin/sources/${sourceId}/file`, {})
  if (file.size > upload.maxBytes) throw new FileTooLargeError()
  let put: Response
  try {
    put = await fetch(upload.uploadUrl, {
      method: 'PUT',
      headers: { 'Content-Type': upload.contentType },
      body: file,
    })
  } catch {
    throw new ApiError(0, { errorCode: 'network_error' })
  }
  if (!put.ok) throw new ApiError(put.status, { errorCode: 'upload_failed' })
  await request(`/api/admin/sources/${sourceId}/file/complete`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ key: upload.key, fileName: file.name }),
  })
}
