// Turns a render-reader run into a BaytReel import file (docs/listing-import-format.md), using the
// config's "export" mapping. The admin uploads the result to the agency's file source.
// Usage: node export.mjs <config.json> <run dir> [--out file]
import fs from 'node:fs'
import path from 'node:path'
import { parseArgs } from 'node:util'

const { values: opts, positionals } = parseArgs({
  allowPositionals: true,
  options: { out: { type: 'string' } },
})
if (positionals.length !== 2) {
  console.error('Usage: node export.mjs <config.json> <run dir> [--out file]')
  process.exit(2)
}

const config = JSON.parse(fs.readFileSync(positionals[0], 'utf8'))
const runDir = positionals[1]
const mapping = config.export
if (!mapping?.fields) {
  console.error('The config has no "export" mapping.')
  process.exit(2)
}

const statsFile = path.join(runDir, 'stats.json')
const stats = fs.existsSync(statsFile) ? JSON.parse(fs.readFileSync(statsFile, 'utf8')) : {}
const rows = fs
  .readFileSync(path.join(runDir, 'listings.jsonl'), 'utf8')
  .split('\n')
  .filter(Boolean)
  .map((l) => JSON.parse(l))

/** A rule is a path ("detail.price"), a list of paths tried in order, or { paths, pattern, all }. */
function pick(row, rule) {
  const spec = typeof rule === 'string' || Array.isArray(rule) ? { paths: [rule].flat() } : { ...rule, paths: [rule.paths ?? rule.path].flat() }
  for (const p of spec.paths) {
    let value = p.split('.').reduce((v, k) => (v == null ? v : v[k]), row)
    if (Array.isArray(value) && !spec.all) value = value[0]
    if (spec.pattern && typeof value === 'string') {
      const m = value.match(new RegExp(spec.pattern))
      value = m ? (m[1] ?? m[0]).trim() : null
    }
    if (Array.isArray(value) ? value.length > 0 : value != null && String(value).trim() !== '') return value
  }
  return spec.all ? [] : null
}

const lines = [
  JSON.stringify({
    format: 'baytreel.listings.v1',
    complete: stats.complete === true,
    expected: stats.complete ? stats.listingsFound : undefined,
    producer: 'render-reader',
    readAt: stats.startedAt,
  }),
]
for (const row of rows) {
  if (!row.detail) {
    lines.push(JSON.stringify({ externalId: row.externalId, url: row.url, error: row.error ?? 'not read' }))
    continue
  }
  const out = { externalId: row.externalId, url: row.url }
  for (const [field, rule] of Object.entries(mapping.fields)) out[field] = pick(row, field === 'photos' ? { ...(typeof rule === 'object' && !Array.isArray(rule) ? rule : { paths: rule }), all: true } : rule)
  out.attributes = {}
  for (const [name, rule] of Object.entries(mapping.attributes ?? {})) {
    const value = pick(row, rule)
    if (value != null) out.attributes[name] = value
  }
  lines.push(JSON.stringify(out))
}

const target = opts.out ?? path.join(runDir, 'import.jsonl')
fs.writeFileSync(target, lines.join('\n') + '\n')
console.error(`${rows.length} rows written to ${target}; complete: ${stats.complete === true}`)
