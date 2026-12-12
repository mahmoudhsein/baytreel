/**
 * Thin wrapper around fetch for the BaytReel API.
 * In development Vite proxies /api and /health to the API (see vite.config.ts);
 * in production set VITE_API_BASE_URL if the API lives on another origin.
 */
const baseUrl = import.meta.env.VITE_API_BASE_URL ?? ''

/** RFC 7807 problem details as returned by the API. */
export interface ProblemDetails {
  status?: number
  title?: string
  /** Machine-readable code for the whole request, e.g. "otp_invalid". */
  errorCode?: string
  /** Validation codes per field, e.g. { email: ["invalid_email"] }. */
  errors?: Record<string, string[]>
}

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly problem: ProblemDetails = {},
    public readonly retryAfterSeconds?: number,
  ) {
    super(problem.title ?? `Request failed with ${status}`)
    this.name = 'ApiError'
  }

  get errorCode(): string | undefined {
    return this.problem.errorCode
  }

  get fieldErrors(): Record<string, string[]> {
    return this.problem.errors ?? {}
  }
}

let getAccessToken: () => string | null = () => null
let getAgencyId: () => string | null = () => null
let onUnauthorized: () => void = () => {}

/** User-level paths: the API never reads the agency header there. */
const USER_LEVEL_PATHS = ['/api/admin', '/api/auth', '/api/me']

/**
 * Wires the client to the session: where to read the token and the current agency (sent as
 * X-Agency-Id on agency requests), and what to do on a 401.
 */
export function configureAuth(options: {
  getToken: () => string | null
  getAgencyId?: () => string | null
  onUnauthorized: () => void
}) {
  getAccessToken = options.getToken
  getAgencyId = options.getAgencyId ?? (() => null)
  onUnauthorized = options.onUnauthorized
}

/** A request that throws ApiError unless the response is 2xx; for endpoints without a JSON body. */
export async function request(path: string, init: RequestInit = {}): Promise<Response> {
  const headers = new Headers(init.headers)
  headers.set('Accept', 'application/json')
  const token = getAccessToken()
  if (token) {
    headers.set('Authorization', `Bearer ${token}`)
  }
  const agencyId = getAgencyId()
  if (agencyId && path.startsWith('/api/') && !USER_LEVEL_PATHS.some((p) => path.startsWith(p))) {
    headers.set('X-Agency-Id', agencyId)
  }

  let response: Response
  try {
    response = await fetch(`${baseUrl}${path}`, { ...init, headers })
  } catch {
    throw new ApiError(0, { errorCode: 'network_error' })
  }

  if (!response.ok) {
    if (response.status === 401 && token) {
      onUnauthorized()
    }
    const problem = await readProblem(response)
    const retryAfter = Number(response.headers.get('Retry-After'))
    throw new ApiError(
      response.status,
      problem,
      Number.isFinite(retryAfter) && retryAfter > 0 ? retryAfter : undefined,
    )
  }
  return response
}

async function readProblem(response: Response): Promise<ProblemDetails> {
  try {
    return (await response.json()) as ProblemDetails
  } catch {
    return {}
  }
}

function jsonBody(method: string, body: unknown): RequestInit {
  return { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
}

export async function getJson<T>(path: string): Promise<T> {
  return (await (await request(path)).json()) as T
}

export async function postJson<T>(path: string, body: unknown): Promise<T> {
  return (await (await request(path, jsonBody('POST', body))).json()) as T
}

/** POST that expects no response body (204). */
export async function postEmpty(path: string, body: unknown = {}): Promise<void> {
  await request(path, jsonBody('POST', body))
}

/** PUT; pass expectBody false for endpoints that answer 204. */
export async function putJson<T>(path: string, body: unknown, expectBody = true): Promise<T> {
  const response = await request(path, jsonBody('PUT', body))
  return (expectBody ? await response.json() : undefined) as T
}

export async function patchJson<T>(path: string, body: unknown): Promise<T> {
  return (await (await request(path, jsonBody('PATCH', body))).json()) as T
}

/** POST of a multipart form (file uploads); the browser sets the boundary header. */
export async function postForm<T>(path: string, body: FormData): Promise<T> {
  return (await (await request(path, { method: 'POST', body })).json()) as T
}

/**
 * POST that keeps going if the page is closed or navigated away from, and never throws.
 * Sends the session token if there is one.
 */
export function postBeacon(path: string, body: unknown): void {
  const headers: Record<string, string> = { 'Content-Type': 'application/json' }
  const token = getAccessToken()
  if (token) headers.Authorization = `Bearer ${token}`
  fetch(`${baseUrl}${path}`, {
    method: 'POST',
    headers,
    body: JSON.stringify(body),
    keepalive: true,
  }).catch(() => {})
}

/** DELETE that expects no response body (204). */
export async function deleteJson(path: string): Promise<void> {
  await request(path, { method: 'DELETE' })
}

export async function isApiHealthy(): Promise<boolean> {
  try {
    await request('/health')
    return true
  } catch {
    return false
  }
}
