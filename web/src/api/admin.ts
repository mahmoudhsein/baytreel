import type { Impersonation } from './auth'
import { getJson, postJson, putJson, request } from './client'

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
}

export interface AdminSource {
  agencyId: string
  agencyName: string
  source: SourceHealth
}

export interface CreateSourceInput {
  name: string
  kind: 'website'
  config: Record<string, unknown>
  permissionNote: string
  nightlyHourUtc: number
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

export async function stopImpersonation(): Promise<void> {
  await request('/api/admin/impersonation', { method: 'DELETE' })
}
