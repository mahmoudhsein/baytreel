import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join } from 'node:path'
import { describe, expect, it } from 'vitest'

function vueFiles(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name)
    if (statSync(path).isDirectory()) return name === '__tests__' ? [] : vueFiles(path)
    return path.endsWith('.vue') ? [path] : []
  })
}

const files = vueFiles(__dirname).map((path) => ({ path, source: readFileSync(path, 'utf8') }))

/**
 * Components that call the API only for background help (counts, presence, polling) and keep
 * working without it; every other component that calls the API must show its failures.
 */
const BACKGROUND_ONLY = new Set([
  'App.vue',
  'assistant/LeadMatches.vue',
  'fix/ReviewPresence.vue',
  'fix/IssueGroupCard.vue',
  'fix/RunCard.vue',
  'fix/EngagementCard.vue',
  'fix/LiveCard.vue',
  'fix/FixSummary.vue',
  'fix/EngagementStages.vue',
  'core/views/HomeView.vue',
  'core/views/MoreView.vue',
  'core/listings/ListingRow.vue',
])

describe('errors are never silent', () => {
  it('every component that calls the API shows a failed request', () => {
    const silent = files
      .filter(({ source }) => /from '@\/api\/(?!errors|client)/.test(source))
      .map(({ path }) => path.slice(__dirname.length + 1))
      .filter((rel) => !BACKGROUND_ONLY.has(rel))
      .filter((rel) => {
        const source = files.find((f) => f.path.endsWith(rel))!.source
        return !/errorMessageKey|applyApiError|fieldErrorKeys/.test(source)
      })
    expect(silent).toEqual([])
  })

  it('an empty catch says why it is safe to ignore the error', () => {
    const bare = files.flatMap(({ path, source }) =>
      [...source.matchAll(/catch(?: \(\w+\))? \{\s*\}/g)].map(() => path),
    )
    expect(bare).toEqual([])
  })

  it('uses error-text, the only styled error class', () => {
    const wrong = files
      .filter(({ source }) => /class="error( [^"]*)?"/.test(source))
      .map(({ path }) => path.slice(__dirname.length + 1))
      .filter((rel) => !['core/components/ImpersonationBanner.vue', 'core/admin/JobsPanel.vue'].includes(rel))
    expect(wrong).toEqual([])
  })
})
