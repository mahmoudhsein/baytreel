# Render reader (pilot only)

A temporary reader for agency websites that only show their listings after JavaScript runs
(architecture §4.5: such sites are handled per case). It drives a headless Chromium with Playwright,
reads the listing cards from the site's index pages and then each listing's page, and writes raw
listings as JSON lines plus a coverage report. It is **not** part of the platform: the nightly sync
will use the agency's API or feed once available. Everything site-specific is in a config file under
`configs/`; the code knows nothing about any agency.

Use only with the agency's permission. It reads politely: one page at a time, a delay between pages,
an honest User-Agent, robots.txt checked for every path, and only hosts on the config's allow-list
(other requests such as analytics are blocked). No contact details are extracted.

```bash
cd tools/render-reader
npm install && npx playwright install chromium
node read.mjs configs/<agency>.json --index-pages 30 --tail-pages 5 --out out/<agency>
node report.mjs out/<agency>/listings.jsonl > out/<agency>/report.md
```

Options: `--index-pages N` reads the first N index pages (newest listings), `--tail-pages N` also
reads the last N pages (oldest), `--delay-ms` overrides the config's delay, `--max-details N` caps
detail pages. Output goes to `out/`, which is git-ignored.
