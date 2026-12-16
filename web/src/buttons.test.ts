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
      for (const old of ['btn-ok', 'btn-small', 'btn-block']) {
        expect(template, `${path} uses ${old}: every button has one size`).not.toMatch(new RegExp(`\\b${old}\\b`))
      }
    }
  })

  it('has no one-off button classes', () => {
    const allowed = new Set(['btn', 'btn-primary', 'btn-danger', 'btn-ghost', 'btn-link'])
    for (const { path, template } of files) {
      for (const [, tag] of template.matchAll(/<(?:button|RouterLink|a)\b[^>]*?class="([^"]*)"/g)) {
        for (const name of (tag ?? '').split(/\s+/).filter((n) => n.startsWith('btn'))) {
          expect(allowed.has(name), `${path}: unknown button class ${name}`).toBe(true)
        }
      }
    }
  })

  it('keeps text-link buttons to the sign-in page', () => {
    for (const { path, template } of files) {
      if (path.endsWith('SignInView.vue')) continue
      expect(template, `${path} uses btn-link: use btn`).not.toMatch(/\bbtn-link\b/)
    }
  })

  it('does not restyle buttons in component CSS', () => {
    const layoutOnly = /^(margin|align-self|justify-self|order|flex-basis|grid-column|grid-row|inset|position)/
    for (const { path, style } of files) {
      for (const [, selector = '', body = ''] of style.matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
        if (!/(\bbutton\b|\.btn\b|\.icon-btn\b)/.test(selector) || /\.arrow\s*$/.test(selector.trim())) continue
        for (const declaration of body.split(';').map((d) => d.trim()).filter(Boolean)) {
          const property = declaration.split(':')[0]?.trim() ?? ''
          expect(layoutOnly.test(property), `${path}: ${selector.trim()} sets ${property}`).toBe(true)
        }
      }
    }
  })
})
