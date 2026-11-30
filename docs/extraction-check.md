# Phase 0a: extraction check of the pilot agency's website

Date: Nov 30, 2026. Site: the pilot agency's public website (about 8,595 live listings per the agency:
7,128 sale, 1,467 rent). Goal (architecture §11, 0a): find out whether the generic, config-driven
`website` source can read the site reliably, or whether we need another source.

## Result

**The site can't be read by the generic page adapter.** It is a single-page JavaScript app: every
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

## What this means for the plan

The design already allows for it (§4.5: "Sites that need JavaScript rendering or block automated
reading are handled per case (ask the agency for a CSV or feed), not by adding a headless browser by
default"). Options, in order of preference:

1. **Feed or API access through the agency's website vendor**, covered by the agency's written
   permission (needed anyway, §12 question 3). We write one coded `ISiteAdapter` for that vendor
   platform; it then serves every agency whose site runs on it, with per-agency configuration only.
   Keeps the nightly sync and costs the agency nothing to maintain.
2. **CSV/XLSX export** from the agency (the `file` source, planned for Phase 1). Would move the
   file source into Phase 0 for the pilot, and syncs only when the agency sends a new file.
3. **Headless rendering** of the public pages. Against the default in §4.5; heavier and fragile.

The generic `website` adapter (sitemap/index + CSS/JSON selectors) is still built in Phase 0 as
planned, since it is the default for other agencies; it is tested against fixture pages.

## Re-running the check

Once access is agreed, re-run the measurement against a sample of a few hundred listings and record:
share of listings with each key field (deal type, category, price, size, bedrooms, area, REF,
photos), REF patterns seen, price formats (currency, per-m², "on request"), and photo URL hosts
(for the source's host allow-list).
