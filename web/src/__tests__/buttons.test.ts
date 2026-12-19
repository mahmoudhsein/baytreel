import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'

const mainCss = readFileSync(resolve(process.cwd(), 'src/assets/main.css'), 'utf8')

const sources = import.meta.glob('../**/*.vue', { query: '?raw', import: 'default', eager: true }) as Record<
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
    const allowed = new Set(['btn', 'btn-primary', 'btn-danger', 'btn-ghost', 'btn-link', 'btn-wide'])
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

  it('gives every <button> a shared class unless it is a toggle or menu control', () => {
    // Tabs, filter chips, nav rows and overlay icons are not action buttons; anything else is.
    const controls = new Set(['chip', 'tab', 'group-head', 'view', 'del', 'item', 'thumb', 'x'])
    for (const { path, template } of files) {
      for (const [, attrs = ''] of template.matchAll(/<button\b((?:"[^"]*"|'[^']*'|[^>"'])*)>/g)) {
        const classes = [...attrs.matchAll(/(?<![:\w-])class="([^"]*)"/g)].flatMap(([, c = '']) => c.split(/\s+/))
        const dynamic = [...attrs.matchAll(/:class="([^"]*)"/g)].map(([, c = '']) => c).join(' ')
        const shared = classes.some((c) => c === 'btn' || c === 'btn-link' || c === 'icon-btn') || /['"](btn|icon-btn)['"]/.test(dynamic)
        const control = classes.some((c) => controls.has(c)) || [...controls].some((c) => dynamic.includes(`'${c}'`))
        expect(shared || control, `${path}: <button class="${classes.join(' ')}"> must use btn or icon-btn`).toBe(true)
      }
    }
  })

  it('has no inline sizes on buttons', () => {
    for (const { path, template } of files) {
      for (const [, attrs = ''] of template.matchAll(/<(?:button|RouterLink|a)\b([^>]*\bclass="[^"]*\b(?:btn|icon-btn)\b[^>]*)>/g)) {
        expect(attrs, `${path}: a button has an inline style`).not.toMatch(/\bstyle=/)
      }
    }
  })

  it('keeps one fixed size for .btn and .icon-btn in main.css', () => {
    const rule = (selector: string) => {
      const start = mainCss.indexOf(`\n${selector} {`)
      return start < 0 ? '' : mainCss.slice(start, mainCss.indexOf('}', start))
    }
    expect(mainCss.length, 'main.css loaded').toBeGreaterThan(1000)
    expect(rule('.btn')).toMatch(/block-size:\s*40px/)
    expect(rule('.btn')).toMatch(/inline-size:\s*fit-content/)
    expect(rule('.btn')).not.toMatch(/min-height/)
    expect(rule('.icon-btn')).toMatch(/inline-size:\s*40px/)
    expect(rule('.icon-btn')).toMatch(/block-size:\s*40px/)
  })

  it('never stretches or resizes a button from a parent rule', () => {
    const banned = /^(align-self|justify-self|flex|flex-grow|width|inline-size|height|block-size|min-|max-|padding|font|line-height|border|transform|zoom|scale)/
    const problems: string[] = []
    for (const { path, style } of files) {
      for (const [, selector = '', body = ''] of style.matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
        if (!/(>\s*\*|\bbutton\b|\.btn\b|\.icon-btn\b)/.test(selector) || /\.arrow\s*$/.test(selector.trim())) continue
        for (const declaration of body.split(';').map((d) => d.trim()).filter(Boolean)) {
          const property = declaration.split(':')[0]?.trim() ?? ''
          if (banned.test(property) && !/^align-self:\s*(flex-start|start|center|flex-end|end)$/.test(declaration)) {
            problems.push(`${path}: ${selector.trim()} sets ${declaration}`)
          }
        }
      }
    }
    expect(problems).toEqual([])
  })

  it('styles tabs and filter chips in one place, and only main.css', () => {
    for (const { path, style } of files) {
      expect(style, `${path} restyles .tab/.chip: they live in main.css`).not.toMatch(/\.(tab|tabs|chip|chips)(?![-\w])[^{}]*\{/)
    }
    const problems: string[] = []
    for (const { path, template } of files) {
      for (const [, attrs = ''] of template.matchAll(/<button\b((?:"[^"]*"|'[^']*'|[^>"'])*)>/g)) {
        const chip = /(?<![:\w-])class="[^"]*\bchip\b/.test(attrs) || /['"]chip['"]/.test(attrs)
        const tab = /(?<![:\w-])class="[^"]*\btab\b/.test(attrs)
        if (chip && !/aria-pressed/.test(attrs)) problems.push(`${path}: a chip shows its state with aria-pressed`)
        if (tab && !/aria-selected/.test(attrs)) problems.push(`${path}: a tab shows its state with aria-selected`)
      }
    }
    expect(problems).toEqual([])
    const rule = (selector: string) => {
      const start = mainCss.indexOf(`\n${selector} {`)
      return start < 0 ? '' : mainCss.slice(start, mainCss.indexOf('}', start))
    }
    expect(mainCss).toMatch(/\.tab,\s*\.chip\s*\{/)
    expect(mainCss).toMatch(/\.tab\[aria-selected='true'\],\s*\.chip\[aria-pressed='true'\]\s*\{[^}]*var\(--ink\)/)
    expect(rule('.chips')).toContain('gap')
  })

  it('shows no hint text and no placeholders: explanations go in an InfoTip', () => {
    const problems: string[] = []
    for (const { path, template } of files) {
      for (const [, attrs = ''] of template.matchAll(/<(?:input|textarea|select)\b((?:"[^"]*"|'[^']*'|[^>"'])*)>/g)) {
        // A search box may say inside itself what it searches, and any input may show an example from
        // a translation key (:placeholder="t(...)"); a literal placeholder is not allowed.
        const placeholder = /(?<![\w:-])placeholder=/.test(attrs) || /(?<![\w-]):placeholder="(?!t\()/.test(attrs)
        if (placeholder && !/type="search"/.test(attrs)) problems.push(`${path}: an input has a placeholder`)
      }
      for (const [, attrs = ''] of template.matchAll(/<(?:p|span|small|div)\b((?:"[^"]*"|'[^']*'|[^>"'])*)>/g)) {
        if (/class="[^"]*\b(hint|help|helper)\b/.test(attrs)) {
          problems.push(`${path}: hint text on screen (${attrs.trim().slice(0, 60)}): use InfoTip`)
        }
      }
    }
    for (const { path, template } of files) {
      for (const [, key = ''] of template.matchAll(/<p\b[^>]*>\s*\{\{\s*t\('([^']*(?:Hint|hint|intro))'/g)) {
        problems.push(`${path}: <p> shows ${key} on screen: use InfoTip`)
      }
    }
    expect(problems).toEqual([])
  })

  it('names buttons by role: Approve/Save/Send are primary, Delete/Remove danger, Next/Back plain', () => {
    const problems: string[] = []
    for (const { path, template } of files) {
      for (const [, attrs = '', body = ''] of template.matchAll(/<button\b((?:"[^"]*"|'[^']*'|[^>"'])*)>([\s\S]*?)<\/button>/g)) {
        const key = body.match(/t\('([^']+)'/)?.[1] ?? ''
        const last = key.split('.').pop() ?? ''
        const classes = attrs
        const primary = /btn-primary/.test(classes)
        const danger = /btn-danger/.test(classes)
        if (/^(next|previous|back|cancel|edit|undo|skip|copy|download)$/.test(last) && (primary || danger))
          problems.push(`${path}: ${key} must be a plain btn`)
        if (/^(delete|remove|reject|discard)$/.test(last) && !danger) problems.push(`${path}: ${key} must be btn-danger`)
        if (/^(save|approve|send|confirm)$/.test(last) && !primary) problems.push(`${path}: ${key} must be btn-primary`)
      }
    }
    expect(problems).toEqual([])
  })
})
