# BaytReel listing import format (v1)

The format a `file` source reads (architecture §4.5). Any producer can write it: the pilot render
reader's `export.mjs`, a future CSV/XLSX converter, or an agency's own export script. Everything
after reading is shared with the other sources (versions, completeness, checks).

## File

JSON Lines, UTF-8: one JSON object per line, at most 100 MB (`FileSource:MaxBytes`). Upload it on
`/admin` → Sources → *Upload file*; each upload replaces the source's previous file and queues one
sync. A file source has no nightly schedule, because re-reading the same file would count missing
listings toward removal without anything having been read again.

### Line 1: header

```json
{"format": "baytreel.listings.v1", "complete": true, "expected": 8625}
```

| Field | Meaning |
| --- | --- |
| `format` | Must be `baytreel.listings.v1`; otherwise the upload is refused (`file_format`). |
| `complete` | `true` only when the file holds the whole source (every listing the agency publishes). A sample says `false`: its listings are updated, but the run is incomplete, so nothing is marked possibly removed. |
| `expected` | Optional. How many listings the source said it had. A file with more than 2% fewer rows (`FileSource:ShortTolerance`) makes the run incomplete (`file_short`). |

Other header fields (`producer`, `readAt`) are ignored.

### Following lines: one listing each

```json
{"externalId": "50272", "url": "https://agency.example/property/50272", "ref": "CD143282",
 "dealType": "Rental", "category": "Apartment", "title": "…", "description": "…",
 "price": "USD 1,200", "location": "Achrafieh, Beirut",
 "photos": ["https://cdn.example/1.jpg"], "attributes": {"bedrooms": "3", "size_sqm": "150"}}
```

| Field | Meaning |
| --- | --- |
| `externalId` | Required, unique in the file: the producer's stable id for the listing (page id, CRM id). |
| `url` | The listing's public page, if any. |
| `ref`, `title`, `description`, `location`, `category` | Text as the agency shows it. |
| `dealType` | The agency's word; the source's `dealTypeMap` setting maps it (`{"Rental": "rent", "Sale": "sale"}`). |
| `price` | `"USD 250,000"`, `"$1,200"` or a number; `currency` overrides, the source's `defaultCurrency` (USD) fills in. |
| `photos` | Absolute http(s) URLs; anything else is dropped. |
| `attributes` | Vertical attributes by name (`bedrooms`, `size_sqm`, `condition`, …). Values the vertical schema rejects are dropped and counted as mapping problems; unknown names are dropped. |

A listing the producer couldn't read is a line with `error` instead of the fields:

```json
{"externalId": "50273", "url": "https://agency.example/property/50273", "error": "Timeout"}
```

It counts as a failed page (more than 2% failed makes the run incomplete); only a short code made
from the error's first word is kept. Unreadable lines, lines without `externalId` and repeated ids
count as failed too.

**Never put contact details in the file** (owner names, phone numbers): the format has no field for
them and fields it doesn't know are ignored.
