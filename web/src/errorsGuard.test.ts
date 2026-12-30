import { describe, expect, it } from 'vitest'

const sources = import.meta.glob(['./**/*.vue', '!./**/__tests__/**'], {
  query: '?raw',
  import: 'default',
  eager: true,
}) as Record<string, string>

const files = Object.entries(sources).map(([path, source]) => ({ path: path.slice(2), source }))

/**
 * Components that call the API only for background help (counts, presence, polling) and keep
 * working without it; every other component that calls the API must show its failures.
 */
const BACKGROUND_ONLY = new Set([
  'App.vue',
  'core/admin/AiProviderAlert.vue',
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
      .map(({ path }) => path)
      .filter((rel) => !BACKGROUND_ONLY.has(rel))
      .filter((rel) => {
        const source = files.find((f) => f.path === rel)!.source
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
      .map(({ path }) => path)
      .filter(
        (rel) =>
          !['core/components/ImpersonationBanner.vue', 'core/admin/JobsPanel.vue'].includes(rel),
      )
    expect(wrong).toEqual([])
  })
})
