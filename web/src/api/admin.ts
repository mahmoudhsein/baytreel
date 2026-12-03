import type { Impersonation } from './auth'
import { ApiError, getJson, postJson, putJson, request } from './client'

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
}

export interface CreateAgencyInput {
  name: string
  slug: string
  ownerPhoneNumber: string
  ownerName?: string
  products: Product[]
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
  /** False for a website source added with its address only, until its reader map is set. */
  readerSetUp?: boolean
  /** A file source's current import file, when one was uploaded. */
  fileUploadedAt?: string | null
  /** The current file's name on the uploader's computer (files uploaded before names were kept have none). */
  fileName?: string | null
}

export interface AdminSource {
  agencyId: string
  agencyName: string
  source: SourceHealth
}

export type SourceKind = 'website' | 'file'

/** A website source starts with its address only; a file source with nothing. */
export interface CreateSourceInput {
  kind: SourceKind
  websiteUrl?: string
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

/** Sets a website source's reader map (where listing pages are and how to read them). */
export const updateSourceConfig = (sourceId: string, config: Record<string, unknown>) =>
  putJson<SourceHealth>(`/api/admin/sources/${sourceId}/config`, { config })

export async function syncSource(sourceId: string): Promise<void> {
  await request(`/api/admin/sources/${sourceId}/sync`, { method: 'POST' })
}

export const listJobs = (status: 'failed' | 'dead') =>
  getJson<AdminJob[]>(`/api/admin/jobs?status=${status}`)

export async function retryJob(jobId: string): Promise<void> {
  await request(`/api/admin/jobs/${jobId}/retry`, { method: 'POST' })
}

export const aiUsage = () => getJson<AiUsage[]>('/api/admin/ai-usage')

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
