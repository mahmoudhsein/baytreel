import { describe, expect, it } from 'vitest'

const sources = import.meta.glob('./**/*.vue', { query: '?raw', import: 'default', eager: true }) as Record<
  string,
  string
>

const files = Object.entries(sources).map(([path, source]) => {
  const [template = '', ...rest] = source.split('<style')
  return { path, template, style: rest.join('<style') }
})

describe('button roles', () => {
  it('finds the components', () => {
    expect(files.length).toBeGreaterThan(20)
  })

  it('uses only the shared button classes', () => {
    for (const { path, template } of files) {
      expect(template, `${path} uses btn-ok: use btn-primary`).not.toMatch(/\bbtn-ok\b/)
    }
  })

  it('keeps text-link buttons to the sign-in page', () => {
    for (const { path, template } of files) {
      if (path.endsWith('SignInView.vue')) continue
      expect(template, `${path} uses btn-link: use btn`).not.toMatch(/\bbtn-link\b/)
    }
  })

  it('does not restyle buttons in component CSS', () => {
    for (const { path, style } of files) {
      expect(style, `${path} restyles .btn`).not.toMatch(/(^|\n)\s*\.btn(-primary|-danger)?\s*[{,:]/)
    }
  })
})
