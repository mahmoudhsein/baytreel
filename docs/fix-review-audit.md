# How the Fix review decides (audit, December 2026)

Every finding on the review page comes from one of the checks below. (AI review findings also pass a second round, described at the end.) Two things apply to **all** of them:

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
| Location vs title | place in the title, location field | Different known place (catalog or aliases) | Needs checking | Strip REF suffixes and allow spelling/articles; building descriptions are not place evidence. Catch-all locations belong to the vague-area rule. Unknown names are not treated as contradictions. |
| Type vs title | property type in the title | Different type | Needs checking | OK. |
| Title format | title, fields | Keyword lists, all capitals, REF in the title; suggests a fact-based title | Likely | Could state the deal type from the site's tag and one unit's bedrooms for a project. Now the text's deal wins, and a project's title never states bedrooms or size. |
| Known typos | wording of the description | Fixed word lists | Sure fix | Changes only the quoted words; standalone size notation retired in the later queue quality pass. |
| Title vs details | title, description, condition/furnishing fields | Contradictions | Needs checking | Not touched by this audit. |
| Vague location, language mismatch | location text, English vs Arabic numbers | Rules | Unchanged | Not touched by this audit. |
| REF mismatch, duplicate REF | title REF, listing REF | Equal after cleanup | Unchanged | Not touched by this audit. |
| Shared cover photo | first photo | Identical image address or banner name | Likely for an explicit banner, otherwise Verify | Refined in the later queue quality pass. |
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

## The second round (AI review)

The AI review no longer shows what the first reader proposed straight away. Each finding it proposes (after the code
checks in `ListingReviewRules`) goes through two more steps, run as provider batches by the same collect job:

1. **A second reader judges.** An independent reader (task `fix.second_review`, configured on a different model from the
   first reader: Sonnet, where the first reader uses the default model) sees the whole listing (title, description, every
   field, the price period, the number of photos) and each proposed finding. It answers **agree**, **disagree** or
   **unsure** with a one-line reason. It only judges: its answer has no field for a value, so it cannot propose or change
   one. Photos themselves are not sent yet; the AI service takes text only.
2. **What it decides.** Disagree removes the finding. Agree keeps it. Unsure goes back to the first reader's model
   (task `fix.recheck_finding`, which takes the settings of `fix.check_listing`) together with the second reader's reason;
   it answers **keep**, **change** or **drop**. A change must quote the listing's words and passes the same code checks as
   the first round (value the vertical accepts, number written in the quote, nothing already covered by a rule, rent
   periods, other areas), and only for the same field; otherwise the finding is dropped. A rent-period question can be
   kept or dropped, never changed into a value.

The safety rule is unchanged and nothing in this round can raise a finding's certainty: every AI finding is *Likely* or
*Needs checking*, never a sure fix, so none can be approved in bulk, and price, deal type, area, location and room-count
findings stay one-by-one.

**When a round can't run.** In doubt, show fewer findings, but never lose the first round's work to a failure of the
second reader: if the second reader's batch can't be sent or it gives no verdict on a finding, that finding stays as the
first round left it (counted as "unjudged"). If the recheck can't be sent or gives no usable answer, the finding the
second reader doubted is dropped.

**Counts.** Each run stores what every step did (`ai_review_runs`: `candidates`, `second_agreed`, `second_removed`,
`second_unsure`, `second_unjudged`, `recheck_kept`, `recheck_changed`, `recheck_dropped`), returned as `secondRound` on
`GET /api/fix/ai-review`, and written to the log line of the run. Removed findings are not stored; a kept finding keeps
the second reader's verdict, reason and the recheck's outcome in its evidence (`second_review`), never shown on a staff
screen. Findings proposed = agreed + removed + unsure + unjudged; findings shown = proposed − removed − recheck dropped.

**Coverage.** The second round judges the AI review's findings. Rule findings are proven by their rules (sure fixes) or
by statistics and the evidence step, and are not sent to it.

`SecondReviewTests` covers the earlier bad cases (a rental marked as sale, a land with a yearly rent price, a project with
many units in English, Arabic and French), the recheck's keep, change and drop, and the rule that the second reader
cannot propose a value; `AiReviewTests` runs the full pipeline and checks the counts.

## Cleanup Rule Spec v0.1 (December 2026)

Rule changes that follow the BaytReel Cleanup Rule Spec v0.1; each spec fixture has a test in `CleanupSpecTests`.

- **Size format (retired)**: writing `sqm`, `SQM` or `m2` instead of `m²` is not a review task. If the structured
  size and text disagree, `area_vs_text` still asks a person to verify. Historical findings and decisions remain readable.
- **Title format**: a slash list that holds a sale/rent headline keeps its words (`Ground-floor shop for rent with high
  ceiling – Mtayleb`); "under construction" is kept; a title with Arabic or ambiguous wording is not rewritten (needs checking).
- **Text wording** (new, `text_wording`): "2 mine from the beach" asks if minutes were meant; "Paint houses" next to townhouses
  asks instead of becoming "penthouses" (the known-typo fix steps aside); "Beautifully apartment" is a Likely candidate.
- **Fact conflict** (new, `fact_conflict`): deal, kind, condition, furnishing, bedrooms and area stated twice in the title, the
  start of the description and the fields; both passages shown, nothing suggested; missing data, several kinds or a project never conflict.
- **Language mismatch**: also kind, deal, condition and furnishing, with both quoted phrases.
- **Starting price**: only when the "from" amount equals the price field (not a deposit, instalment or per-m² figure).
- **Vague location**: "near X" is proximity, not evidence of the area.
- **Duplicate REF** is now a confirmation (needs checking), not a sure fix; **cover photo**: no "watermark" file-name rule,
  development renderings are never asked to be real photos, and with no other photo nothing is suggested.

## Review queue quality pass (December 2026)

- The rule runner no longer generates standalone cosmetic size-unit rewrites. The next deterministic check resolves
  unproduced open rule findings; it never alters the synced listing or prior reviewer decisions.
- Cover reuse is based on the actual HTTP(S) image address, including host, path and query, not the filename or upload
  stamp. A filename can provide banner evidence, but an identical address alone is a manual verification (no suggested
  swap); legitimate development renderings remain excluded. This intentionally favors precision over matching potential
  copies with different addresses.
- Bulk approval is opt-in only for deterministic `known_typo` and `title_format` suggestions. Confirmed suggestions
  remain eligible; likely suggestions require the existing 20-decision/90% sample. Only rule findings with a suggested
  value count toward the sample and eligible count. All AI and all other check codes remain individual review. Overview,
  approval endpoint and group review controls follow the same server policy.
