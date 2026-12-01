# Render reader (pilot only)

A temporary reader for agency websites that only show their listings after JavaScript runs
(architecture §4.5: such sites are handled per case). It drives a headless Chromium with Playwright,
reads the listing cards from the site's index pages and then each listing's page, and writes raw
listings as JSON lines plus a coverage report. It is **not** part of the platform: until the agency's API or feed is available, its output is
exported to the BaytReel import format and uploaded to the agency's `file` source
([docs/listing-import-format.md](../../docs/listing-import-format.md)). Everything site-specific is in a config file under
`configs/`; the code knows nothing about any agency.

Use only with the agency's permission. It reads politely: one page at a time, a delay between pages,
an honest User-Agent, robots.txt checked for every path, and only hosts on the config's allow-list
(other requests such as analytics are blocked). No contact details are extracted.

```bash
cd tools/render-reader
npm install && npx playwright install chromium
node read.mjs configs/<agency>.json --index-pages 30 --tail-pages 5 --out out/<agency>
node report.mjs out/<agency>/listings.jsonl > out/<agency>/report.md

# Full read for the platform, then the import file to upload on /admin → Sources → Upload file
node read.mjs configs/<agency>.json --all --out out/<agency>-full
node export.mjs configs/<agency>.json out/<agency>-full    # writes out/<agency>-full/import.jsonl
```

The import header says `complete: true` only after a `--all` run that reached the last index page
and tried every listing it found; any other run is a sample, which the platform syncs without
treating missing listings as gone. The config's `export` section maps the reader's fields (card,
detail, label/value pairs) to the import fields and vertical attributes.

Options: `--index-pages N` reads the first N index pages (newest listings), `--tail-pages N` also
reads the last N pages (oldest), `--delay-ms` overrides the config's delay, `--max-details N` caps
detail pages. Output goes to `out/`, which is git-ignored.
