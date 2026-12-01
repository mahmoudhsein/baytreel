// Pilot-only reader for agency sites that render their listings with JavaScript. See README.md.
import { chromium } from 'playwright'
import fs from 'node:fs'
import path from 'node:path'
import { parseArgs } from 'node:util'

const { values: opts, positionals } = parseArgs({
  allowPositionals: true,
  options: {
    'index-pages': { type: 'string', default: '10' },
    all: { type: 'boolean', default: false },
    'tail-pages': { type: 'string', default: '0' },
    'max-details': { type: 'string' },
    'delay-ms': { type: 'string' },
    out: { type: 'string', default: 'out/run' },
  },
})
if (positionals.length !== 1) {
  console.error('Usage: node read.mjs <config.json> [--all | --index-pages N] [--tail-pages N] [--out dir]')
  process.exit(2)
}

const config = JSON.parse(fs.readFileSync(positionals[0], 'utf8'))
const delayMs = Number(opts['delay-ms'] ?? config.delayMs ?? 1500)
const allowed = new Set(config.allowedHosts)
fs.mkdirSync(opts.out, { recursive: true })

const sleep = (ms) => new Promise((r) => setTimeout(r, ms))
const log = (...a) => console.error(new Date().toISOString(), ...a)
const firstLine = (e) => String(e?.message ?? e).split('\n')[0]

// --- robots.txt (the "User-agent: *" group; enough for a polite pilot read) ---
async function loadRobots(page) {
  // Through the browser, so it uses the same network settings and User-Agent as the pages.
  const res = await page.goto(new URL('/robots.txt', config.baseUrl).href)
  if (!res?.ok()) return []
  const rules = []
  let applies = false
  for (const raw of (await res.text()).split('\n')) {
    const line = raw.replace(/#.*/, '').trim()
    const [key, ...rest] = line.split(':')
    const value = rest.join(':').trim()
    if (/^user-agent$/i.test(key)) applies = value === '*'
    else if (applies && /^(dis)?allow$/i.test(key) && value)
      rules.push({ allow: /^allow$/i.test(key), path: value })
  }
  return rules
}

function robotsAllows(rules, pathname) {
  let best = { allow: true, path: '' }
  for (const r of rules) if (pathname.startsWith(r.path) && r.path.length > best.path.length) best = r
  return best.allow
}

// --- extraction, driven entirely by the config ---
async function extractField(scope, spec) {
  return scope.evaluate((root, spec) => {
    const nodes = [...root.querySelectorAll(spec.selector)]
    const read = (el) => {
      if (spec.attribute) return el.getAttribute(spec.attribute)
      if (spec.ownText)
        return [...el.childNodes]
          .filter((n) => n.nodeType === 3)
          .map((n) => n.textContent)
          .join(' ')
      return spec.multiline ? el.innerText : el.textContent
    }
    const clean = (v) =>
      (v == null ? null : spec.multiline ? v.trim() : v.replace(/\s+/g, ' ').trim()) || null
    if (spec.all) return nodes.map(read).map(clean).filter(Boolean)
    const el = spec.last ? nodes.at(-1) : nodes[spec.nth ?? 0]
    return el ? clean(read(el)) : null
  }, spec)
}

async function extractFields(scope, fields) {
  const out = {}
  for (const [name, spec] of Object.entries(fields)) out[name] = await extractField(scope, spec)
  return out
}

async function main() {
  const browser = await chromium.launch()
  const context = await browser.newContext({ userAgent: config.userAgent })
  const stats = {
    startedAt: new Date().toISOString(),
    blockedRequests: 0,
    indexPagesRead: 0,
    failedDetails: [],
  }
  // Only allow-listed hosts; analytics and anything else are dropped before they leave.
  await context.route('**/*', (route) => {
    const url = route.request().url()
    if (url.startsWith('data:') || allowed.has(new URL(url).host)) return route.continue()
    stats.blockedRequests++
    return route.abort()
  })
  const page = await context.newPage()
  const robots = await loadRobots(page)

  const assertAllowed = (p) => {
    if (!robotsAllows(robots, p)) throw new Error(`robots.txt disallows ${p}`)
  }

  // 1. Index pages: each card gives the listing's id plus the fields shown on the card.
  const cards = new Map()
  const idPattern = new RegExp(config.index.externalIdPattern)
  const idx = config.index

  async function readCards() {
    await page.waitForSelector(idx.card, { timeout: 30000 })
    for (const h of await page.$$(idx.card)) {
      const href = await h.getAttribute('href')
      const id = href?.match(idPattern)?.[1]
      if (!id || cards.has(id)) continue
      cards.set(id, {
        externalId: id,
        url: new URL(href, config.baseUrl).href,
        card: await extractFields(h, idx.cardFields),
      })
    }
    stats.indexPagesRead++
  }

  const activePage = async () => (await page.textContent(idx.activePage))?.replace(/\D+/g, '') ?? '?'

  async function clickAndWait(selector) {
    const before = await page.$eval(idx.card, (a) => a.getAttribute('href')).catch(() => null)
    await page.click(selector)
    await page.waitForFunction(
      ([sel, prev]) => document.querySelector(sel)?.getAttribute('href') !== prev,
      [idx.card, before],
      { timeout: 30000 },
    )
    await sleep(delayMs)
  }

  assertAllowed(idx.path)
  await page.goto(new URL(idx.path, config.baseUrl).href, { waitUntil: 'networkidle', timeout: 60000 })
  // --all reads every index page; the run is then complete (the platform may count missing listings
  // toward removal) only if it reached the last page and read every detail page it found.
  const headPages = opts.all ? Infinity : Number(opts['index-pages'])
  stats.indexComplete = false
  for (let i = 0; i < headPages; i++) {
    await readCards()
    log(`index page ${await activePage()}: ${cards.size} listings so far`)
    if (!(await page.$(idx.nextButton))) {
      stats.indexComplete = true
      break
    }
    if (i === headPages - 1) break
    await clickAndWait(idx.nextButton)
  }

  const tailPages = Number(opts['tail-pages'])
  if (tailPages > 0 && (await page.$(idx.lastButton))) {
    await clickAndWait(idx.lastButton)
    stats.lastPageNumber = Number(await activePage())
    stats.lastPageCards = (await page.$$(idx.card)).length
    for (let i = 0; i < tailPages; i++) {
      await readCards()
      log(`index page ${await activePage()} (tail): ${cards.size} listings so far`)
      if (i === tailPages - 1 || !(await page.$(idx.previousButton))) break
      await clickAndWait(idx.previousButton)
    }
  }

  // 2. Detail pages.
  const out = fs.createWriteStream(path.join(opts.out, 'listings.jsonl'))
  const max = opts['max-details'] ? Number(opts['max-details']) : undefined
  const list = [...cards.values()].slice(0, max)
  const det = config.detail
  let n = 0
  for (const item of list) {
    n++
    const p = det.pathTemplate.replace('{id}', item.externalId)
    try {
      assertAllowed(p)
      await page.goto(new URL(p, config.baseUrl).href, { waitUntil: 'networkidle', timeout: 45000 })
      await page.waitForSelector(det.ready, { timeout: 20000 })
      const fields = await extractFields(await page.$('body'), det.fields)
      const pairs = {}
      if (det.labelValuePairs) {
        const lv = det.labelValuePairs
        for (const row of await page.$$(lv.row)) {
          const label = (await row.$eval(lv.label, (e) => e.textContent).catch(() => ''))?.trim()
          const value = (await row.$eval(lv.value, (e) => e.textContent).catch(() => ''))?.trim()
          if (label) pairs[label] = value || null
        }
      }
      out.write(JSON.stringify({ ...item, detail: { ...fields, pairs }, readAt: new Date().toISOString() }) + '\n')
    } catch (e) {
      stats.failedDetails.push({ externalId: item.externalId, error: firstLine(e) })
      out.write(JSON.stringify({ ...item, detail: null, error: firstLine(e) }) + '\n')
    }
    if (n % 25 === 0) log(`details ${n}/${list.length}, failed ${stats.failedDetails.length}`)
    await sleep(delayMs)
  }
  await new Promise((r) => out.end(r))

  stats.finishedAt = new Date().toISOString()
  stats.listingsFound = cards.size
  stats.detailsRead = list.length
  stats.complete = stats.indexComplete && list.length === cards.size
  fs.writeFileSync(path.join(opts.out, 'stats.json'), JSON.stringify(stats, null, 2))
  log('done', JSON.stringify({ ...stats, failedDetails: stats.failedDetails.length }))
  await browser.close()
}

main().catch((e) => {
  console.error(e)
  process.exit(1)
})
