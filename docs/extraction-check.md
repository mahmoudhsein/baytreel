# Phase 0a: extraction check of the pilot agency's website

Date: Nov 30, 2026. Site: the pilot agency's public website (about 8,595 live listings per the agency:
7,128 sale, 1,467 rent). Goal (architecture §11, 0a): find out whether the generic, config-driven
`website` source can read the site reliably, or whether we need another source.

## Result

**The site can't be read by the generic page adapter**, but it renders reliably in a browser (sample below). It is a single-page JavaScript app: every
URL returns the same ~1.9 KB HTML shell with an empty `<div id="root">`, and the listing data is
loaded by the browser from a separate JSON API run by the site's vendor platform (a different
host from the agency's domain), which requires an API key header.

| Check | Finding |
| --- | --- |
| robots.txt | Present. Allows `/all-properties` and `/property/`; disallows account pages only |
| Sitemap | None. `/sitemap.xml` and `/sitemap_index.xml` return the app shell (HTTP 200, HTML) |
| Property page (`/property/{id}`) | App shell only: no title, price, fields, photos, JSON-LD or Open Graph data per listing (the `og:*` tags are the same site-wide values on every page) |
| Listing index (`/all-properties`) | App shell only |
| Data source | Browser calls the vendor's JSON API (`/api/Web/Properties`, `/Filters`, `/Lookups`, `/Types`, agent listings). Needs an API key sent by the page script |
| Server | IIS / ASP.NET; responds fast; no blocking or rate limiting seen on 6 requests |

Field coverage, REF format, price formats and photo URLs could therefore **not** be measured from
the public pages. We did not call the vendor API with the key embedded in the page script: that is
not reading public pages, and it needs the agency's (and possibly the vendor's) agreement.

## Decision and sample read (pilot only)

mahmoud chose to read the pilot agency's site in a headless browser for the pilot, as for the demo,
and to ask the agency for API access as the real source later. `tools/render-reader` does that: a
small Playwright script driven by a config file (`configs/pilot.json`); the code knows nothing about
the agency. It is a tool, not part of the platform, and the nightly sync will not use it. It reads
politely: one page at a time with a 1.5 s delay, honest User-Agent, robots.txt checked for every
path, and only allow-listed hosts (1,430 other requests, mostly analytics, were blocked). The page's
own script still calls the vendor API to render each page, as in any visitor's browser; we never
call that API ourselves.

Sample: the newest 270 listings (index pages 1–30) and the oldest 84 (pages 950–959), 354 in all.

| Measure | Result |
| --- | --- |
| Detail pages read | 354 of 354, none failed |
| Speed | 6.5 s per listing including the delay, so ≈ 15.5 hours for the full ~8,600 at this pace |
| Index size | 959 pages × 9 cards (last page 3) ≈ 8,625 listings; the agency says ≈ 8,595. This count is the completeness signal for a full run |
| Deal type, category, price, title, REF, location, description, listed date, payment type | 100% |
| Size | 99.7% |
| Photos | 99.7% (median 5 per listing, max 18) |
| Bedrooms / bathrooms | 72.6% / 79.1% overall; **100% of apartments** (the gaps are land and commercial) |
| Condition | 90.1%; furnished 13%; amenities 45% |
| Deal types | Sale 302, Rental 52 (the site says "Rental", mapped to `rent`) |
| Categories | Apartment 208, Land 71, Commercial 51, Buildings 7, Villa 7, Chalet 6, House 4 |

**Formats**

- **Price:** always `USD 123,456` (100% parsed, all USD). No zero prices; 2 sales under $15,000 and no
  rents over $15,000/month in the sample. The card and detail prices always agree.
- **REF:** two letters + 5 or 6 digits (`CD143282`) for 99%, shown with a leading `#` on 79% of
  cards. Over 40 different letter prefixes (agent or branch codes, to be confirmed with the agency).
  Odd ones: one REF with a trailing `!`, one that is a sentence, one that is just `1`. One REF used by
  3 listings. 77% of titles repeat the REF, and in 2 it differs from the REF field.
- **Size and bedrooms:** plain numbers; the unit is m².
- **Location:** "Area, District" for 97%; 21 say "Other in …".
- **Listed date:** `dd/mm/yyyy` for all; 2026 for 270, 2024 for 84 (the oldest pages).
- **Titles:** 68% are slash-separated keyword lists, 81% contain Arabic; 93% of descriptions do.
- **Photos:** on `confidence-cdn.s3.us-east-2.amazonaws.com` (85%) and `admin.mearealestate.com`
  (15%); both go on the source's host allow-list. Many first photos are shared template images
  (an "OLX SALE" banner leads 92 listings; four other templates lead 145 more). That is a Fix finding,
  not an extraction problem.

**What this tells Fix already (from 354 listings, so only indicative):** template cover photos, REFs
in titles that don't match the REF field, duplicate REFs, keyword-list titles, a rent written in a
sale listing's title, sale prices that look too low, and missing bedrooms outside apartments.

## Still to do

1. Ask the agency (and its website vendor) for a feed or API access, covered by the written
   permission (§12 question 3). Then write one `ISiteAdapter` for that vendor platform and retire the
   render reader.
2. Until then, the pilot's Fix run can use one full render-reader run (≈ 15 hours, overnight) loaded
   through the listing store. No nightly sync from it.
3. The generic `website` adapter (sitemap/index + selectors) is still built in Phase 0 as the
   default for other agencies, tested against fixture pages.
