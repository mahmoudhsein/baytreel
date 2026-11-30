// Coverage report for a render-reader run: which fields are present, and in what formats.
// Usage: node report.mjs out/<run>/listings.jsonl [stats.json] > report.md
import fs from 'node:fs'
import path from 'node:path'

const file = process.argv[2]
if (!file) {
  console.error('Usage: node report.mjs <listings.jsonl> [stats.json]')
  process.exit(2)
}
const statsFile = process.argv[3] ?? path.join(path.dirname(file), 'stats.json')
const stats = fs.existsSync(statsFile) ? JSON.parse(fs.readFileSync(statsFile, 'utf8')) : {}
const rows = fs
  .readFileSync(file, 'utf8')
  .split('\n')
  .filter(Boolean)
  .map((l) => JSON.parse(l))
const ok = rows.filter((r) => r.detail)

const pct = (n, d = ok.length) => (d ? `${((100 * n) / d).toFixed(1)}%` : '–')
const count = (xs) => {
  const m = new Map()
  for (const x of xs) m.set(x, (m.get(x) ?? 0) + 1)
  return [...m.entries()].sort((a, b) => b[1] - a[1])
}
const table = (head, body) =>
  [`| ${head.join(' | ')} |`, `| ${head.map(() => '---').join(' | ')} |`, ...body.map((r) => `| ${r.join(' | ')} |`)].join('\n')
const top = (entries, n = 10) => entries.slice(0, n)
const shape = (s) =>
  s
    .replace(/[A-Za-z]/g, 'A')
    .replace(/\d/g, '9')
    .replace(/A+/g, (m) => `A{${m.length}}`)
    .replace(/9+/g, (m) => `9{${m.length}}`)

const normRef = (s) => (s ?? '').replace(/^#+/, '').trim().toUpperCase()
const parsePrice = (s) => {
  const m = (s ?? '').match(/^(USD|\$|LBP|EUR)?\s*([\d,]+)$/i)
  return m ? { currency: (m[1] ?? '').toUpperCase(), amount: Number(m[2].replace(/,/g, '')) } : null
}
const isNum = (s) => /^\d+(\.\d+)?$/.test((s ?? '').trim())

const out = []
out.push(`# Render reader report`, '')
out.push(
  `Listings found on index pages: **${rows.length}**. Detail pages read: **${ok.length}** ` +
    `(${rows.length - ok.length} failed). Index pages read: ${stats.indexPagesRead ?? '?'}` +
    (stats.lastPageNumber ? `; the index has **${stats.lastPageNumber} pages** (≈ ${(stats.lastPageNumber - 1) * 9 + (stats.lastPageCards ?? 0)} listings at 9 per page)` : '') +
    `. Requests to hosts outside the allow-list blocked: ${stats.blockedRequests ?? '?'}.`,
  '',
)
if (stats.startedAt && stats.finishedAt) {
  const secs = (new Date(stats.finishedAt) - new Date(stats.startedAt)) / 1000
  out.push(`Duration: ${(secs / 60).toFixed(1)} min (${(secs / Math.max(ok.length, 1)).toFixed(1)} s per listing, delay included).`, '')
}

// Field coverage.
const field = (get) => ok.filter((r) => {
  const v = get(r)
  return Array.isArray(v) ? v.length > 0 : v != null && String(v).trim() !== ''
}).length
const fields = [
  ['Deal type (card)', (r) => r.card.dealType],
  ['Category (card)', (r) => r.card.category],
  ['Price', (r) => r.detail.price],
  ['Title', (r) => r.detail.title],
  ['REF (card or Reference field)', (r) => r.card.ref || r.detail.pairs?.Reference],
  ['Location', (r) => r.detail.location],
  ['Size', (r) => r.detail.size],
  ['Bedrooms', (r) => r.detail.bedrooms],
  ['Bathrooms', (r) => r.detail.bathrooms],
  ['Description', (r) => r.detail.description],
  ['Photos (at least one)', (r) => r.detail.photos],
  ['Amenities (at least one)', (r) => r.detail.amenities],
  ['Listed date', (r) => r.detail.pairs?.Listed],
  ['Condition', (r) => r.detail.pairs?.Condition],
  ['Furnished', (r) => r.detail.pairs?.Furnished],
  ['Payment type', (r) => r.detail.pairs?.['Payment Type']],
]
out.push('## Field coverage', '', table(['Field', 'Listings with it', 'Share'], fields.map(([n, g]) => [n, field(g), pct(field(g))])), '')

const apartments = ok.filter((r) => /apartment/i.test(r.card.category ?? ''))
if (apartments.length)
  out.push(`Apartments only (${apartments.length}): bedrooms ${pct(apartments.filter((r) => r.detail.bedrooms).length, apartments.length)}, size ${pct(apartments.filter((r) => r.detail.size).length, apartments.length)}.`, '')

const pairLabels = count(ok.flatMap((r) => Object.keys(r.detail.pairs ?? {})))
out.push('Label/value fields seen on detail pages: ' + pairLabels.map(([k, n]) => `${k} (${n})`).join(', ') + '.', '')

// Deal type and category.
out.push('## Deal type and category', '')
out.push(table(['Deal type', 'Listings'], count(ok.map((r) => r.card.dealType ?? '(none)')).map(([k, n]) => [k, n])), '')
out.push(table(['Category', 'Listings'], count(ok.map((r) => r.card.category ?? '(none)')).map(([k, n]) => [k, n])), '')
const titleSaysRent = ok.filter((r) => /\bfor rent\b|\brental\b/i.test(r.detail.title ?? '') && /sale/i.test(r.card.dealType ?? ''))
const titleSaysSale = ok.filter((r) => /\bfor sale\b/i.test(r.detail.title ?? '') && /rent/i.test(r.card.dealType ?? ''))
out.push(`Title says rent but deal type is sale: ${titleSaysRent.length}. Title says sale but deal type is rent: ${titleSaysSale.length}.`, '')

// Prices.
out.push('## Prices', '')
const priceShapes = count(ok.map((r) => (r.detail.price ? shape(r.detail.price) : '(empty)')))
out.push(table(['Price format', 'Listings'], top(priceShapes).map(([k, n]) => [`\`${k}\``, n])), '')
const parsed = ok.map((r) => ({ r, p: parsePrice(r.detail.price) }))
out.push(`Parsed as a number: ${pct(parsed.filter((x) => x.p).length)}. Currencies: ${count(parsed.filter((x) => x.p).map((x) => x.p.currency || '(none)')).map(([k, n]) => `${k} ${n}`).join(', ')}.`)
const zero = parsed.filter((x) => x.p && x.p.amount === 0).length
const lowSale = parsed.filter((x) => x.p && x.p.amount > 0 && x.p.amount < 15000 && /sale/i.test(x.r.card.dealType ?? '')).length
const highRent = parsed.filter((x) => x.p && x.p.amount > 15000 && /rent/i.test(x.r.card.dealType ?? '')).length
out.push(`Price 0: ${zero}. Sale under $15,000: ${lowSale}. Rent over $15,000/month: ${highRent}.`, '')
const cardDetailPriceDiff = ok.filter((r) => r.card.price && r.detail.price && r.card.price !== r.detail.price).length
out.push(`Card price differs from detail price: ${cardDetailPriceDiff}.`, '')

// REFs.
out.push('## REF codes', '')
const refs = ok.map((r) => normRef(r.card.ref || r.detail.pairs?.Reference)).filter(Boolean)
out.push(table(['REF shape', 'Listings'], top(count(refs.map(shape))).map(([k, n]) => [`\`${k}\``, n])), '')
out.push('Letter prefixes: ' + top(count(refs.map((r) => r.match(/^[A-Z]+/)?.[0] ?? '(none)')), 40).map(([k, n]) => `${k} ${n}`).join(', ') + '.', '')
const dupRefs = count(refs).filter(([, n]) => n > 1)
out.push(`Duplicate REFs in the sample: ${dupRefs.length}${dupRefs.length ? ' (' + dupRefs.slice(0, 10).map(([k, n]) => `${k}×${n}`).join(', ') + ')' : ''}.`)
const hashInRef = ok.filter((r) => /^#/.test(r.card.ref ?? '')).length
out.push(`REF shown with a leading "#" on the card: ${hashInRef}.`)
const refInTitle = ok.filter((r) => /REF\s*#/i.test(r.detail.title ?? '')).length
const refMismatch = ok.filter((r) => {
  const t = (r.detail.title ?? '').match(/REF\s*#+\s*([A-Z]+\d+)/i)?.[1]
  const ref = normRef(r.card.ref || r.detail.pairs?.Reference)
  return t && ref && t.toUpperCase() !== ref
}).length
out.push(`REF written inside the title: ${refInTitle} (${pct(refInTitle)}); title REF differs from the REF field: ${refMismatch}.`, '')

// Other formats.
out.push('## Other formats', '')
out.push(`Size is a plain number: ${pct(ok.filter((r) => isNum(r.detail.size)).length, ok.filter((r) => r.detail.size).length || 1)} of listings with a size (unit m² from the card).`)
out.push(`Bedrooms is a plain number: ${pct(ok.filter((r) => isNum(r.detail.bedrooms)).length, ok.filter((r) => r.detail.bedrooms).length || 1)}.`)
out.push(`Location as "Area, District": ${pct(ok.filter((r) => /^[^,]+, [^,]+$/.test(r.detail.location ?? '')).length)}; "Other in …": ${ok.filter((r) => /^Other in /i.test(r.detail.location ?? '')).length}.`)
out.push(`Listed date formats: ${count(ok.map((r) => (r.detail.pairs?.Listed ? shape(r.detail.pairs.Listed) : '(none)'))).map(([k, n]) => `\`${k}\` ${n}`).join(', ')}.`)
const years = count(ok.map((r) => r.detail.pairs?.Listed?.match(/(\d{4})$/)?.[1] ?? '(none)')).sort()
out.push(`Listed year: ${years.map(([k, n]) => `${k} ${n}`).join(', ')}.`)
const titleSlashes = ok.filter((r) => ((r.detail.title ?? '').match(/\//g) ?? []).length >= 3).length
out.push(`Titles that are slash-separated keyword lists (3+ "/"): ${titleSlashes} (${pct(titleSlashes)}).`)
const arabicInTitle = ok.filter((r) => /[؀-ۿ]/.test(r.detail.title ?? '')).length
out.push(`Titles with Arabic script: ${pct(arabicInTitle)}. Descriptions with Arabic script: ${pct(ok.filter((r) => /[؀-ۿ]/.test(r.detail.description ?? '')).length)}.`, '')

// Photos.
out.push('## Photos', '')
const photos = ok.flatMap((r) => r.detail.photos ?? [])
const perListing = ok.map((r) => (r.detail.photos ?? []).length).sort((a, b) => a - b)
out.push(`Photos: ${photos.length} in total; per listing median ${perListing[Math.floor(perListing.length / 2)] ?? 0}, min ${perListing[0] ?? 0}, max ${perListing.at(-1) ?? 0}.`)
out.push('Hosts: ' + count(photos.map((u) => { try { return new URL(u).host } catch { return '(bad url)' } })).map(([k, n]) => `${k} (${n})`).join(', ') + '.')
const sharedFirst = count(ok.map((r) => (r.detail.photos ?? [])[0]?.replace(/_\d+\.\w+$/, '')).filter(Boolean)).filter(([, n]) => n > 1)
out.push(`First photos that look like a shared template image (same name before the upload stamp): ${sharedFirst.slice(0, 5).map(([k, n]) => `${k.split('/').pop()}×${n}`).join(', ') || 'none'}.`, '')

// Failures.
if (rows.length - ok.length) {
  out.push('## Failed detail pages', '')
  out.push(table(['Error', 'Pages'], count(rows.filter((r) => !r.detail).map((r) => r.error)).map(([k, n]) => [k, n])), '')
}

console.log(out.join('\n'))
