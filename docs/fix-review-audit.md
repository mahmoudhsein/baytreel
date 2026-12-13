# How the Fix review decides (audit, December 2026)

Every finding on the review page comes from one of the checks below. Two things apply to **all** of them:

1. **The evidence step.** Before a finding is stored, BaytReel reads what it knows about the listing: the title, the
   start of the description (a heading such as "For Rent:"), and any price the text states with its period
   ("$90,000 / year", "per month", "per sqm", "total price"), in English and Arabic. If that explains the current
   value, there is no finding. If the text backs the stored value but a number looks odd, or the text says nothing,
   the finding becomes **Needs checking**: no suggested value, and the card says why.
2. **The safety rule.** A finding that changes a price, a deal type, an area, a location or a room count is never a
   "sure fix" and can never be approved in bulk. Each is looked at one by one.

The sync follows the same principle: the listing's own words decide sale or rent (title, then the description's
heading, then the site's tag, then a price like "per month", then the address path). With no evidence the deal
type stays empty; nothing defaults to Sale.

| Check | What it reads | How it decides | Level now | Known failure modes, and what changed |
|---|---|---|---|---|
| Deal type vs price | deal type, price, title, description | Sale below $15,000 or rent above the rent maximum | Likely when the text itself says the other deal; otherwise Needs checking | Was proven by the title only and ignored the description, and a yearly rent figure looked like a sale. Now reads the description's heading and stated period; a price the text explains ends it. |
| Price per m² | price, size, title, description | Sale price $200–$10,000 with a size over 20 m² | Likely only when the text says per m² next to the price (suggests the total); "total price" ends it; otherwise Needs checking | Never read the text: a rent of $7,500/month on land became "$10,500,000". Fixed. |
| Instalment price | price, group median, text | Far below its group and the text names instalments | Likely | Ends when the text states the price with a period. |
| Price outlier | price per m² against similar listings | Statistics only | Needs checking | Numbers alone are never a fix. Ends when the text explains the price. |
| Text price (`price_vs_text`) | stated price in the description | Differs from the price field | Needs checking | Skipped for projects (the text gives ranges). |
| Starting price | "starting from" in the text | The price is not this unit's | Needs checking | OK. |
| Size, rooms, detail in text | numbers in the description | Text vs field | Needs checking (detail in text: Likely) | Skipped for projects that sell several units ("1 to 4 bedrooms", "from 120 sqm"). |
| Location vs title | place in the title, location field | Different place | Needs checking | OK. |
| Type vs title | property type in the title | Different type | Needs checking | OK. |
| Title format | title, fields | Keyword lists, all capitals, REF in the title; suggests a fact-based title | Likely | Could state the deal type from the site's tag and one unit's bedrooms for a project. Now the text's deal wins, and a project's title never states bedrooms or size. |
| Size format, known typos | wording of the description | Fixed word lists ("200sqm" → "200 m²") | Sure fix | Changes only the quoted words; unchanged. |
| Title vs details | title, description, condition/furnishing fields | Contradictions | Needs checking | Not touched by this audit. |
| Vague location, language mismatch | location text, English vs Arabic numbers | Rules | Unchanged | Not touched by this audit. |
| REF mismatch, duplicate REF | title REF, listing REF | Equal after cleanup | Unchanged | Not touched by this audit. |
| Shared cover photo | first photo file name | Same file or banner name | Unchanged | Not touched by this audit. |
| Near duplicates | fields | Pairs with nothing that disagrees | Likely, never bulk | Not touched by this audit. |
| Missing field, possibly outdated | fields, listing age | Missing or old | Unchanged | Not touched by this audit. |

**Removed** after review on the page: "Photo labels say nothing" (the site's hidden image labels) and "Phone or
commission in the text" (phone numbers and commission wording are the agency's choice).

## The test set

`ReviewAuditTests` runs 32 real-looking listings through every check and the evidence step: rents with yearly
prices, land priced per m² and in total, projects with several units, Arabic and French titles, descriptions with
phone numbers and commission, and awkward wording. For all of them: no sure fix on price, deal type, area or rooms;
no price change unless the text says the price is per m²; no deal-type change the text contradicts; no project
described with one unit's rooms or size; nothing proposes emptying a field.
