# Re-checking deal types of listings imported before the fix

Website syncs used to take the site's own "Sale / Rental" tag at face value. A site's tag can be wrong
(Confidence's KS142060 says "for rent" in its title and $4,500 but was tagged Sale), so listings imported earlier
may carry the wrong deal type. Since the fix the title's words win over the tag, a missing signal leaves the deal
type empty (unknown) and the price period empty, and nothing defaults to Sale.

## 1. See which listings are affected (read only)

Run as the platform role (it sees every agency; add `and agency_id = '<id>'` for one). Nothing is changed.

```sql
select agency_id, ref, deal_type, price_amount, title
from core.listings
where (deal_type = 'sale' and title ~* '(for\s+rent|à\s+louer|للإيجار|للايجار|للأيجار|للتأجير)'
                         and title !~* '(for\s+sale|à\s+vendre|للبيع)')
   or (deal_type = 'rent' and title ~* '(for\s+sale|à\s+vendre|للبيع)'
                         and title !~* '(for\s+rent|à\s+louer|للإيجار|للايجار|للأيجار|للتأجير)')
order by agency_id, ref;
```

Listings whose title says neither are not caught by this query; the Fix review's "Deal type vs price" finding
covers the ones whose price disagrees.

## 2. Correct them

Press **Sync now** again for the agency's website source. The sync re-reads every listing and `ListingStore`
updates a changed deal type (and price period) as a new version in the listing's history, so every change is visible.
A listing whose finding was already approved or rejected by staff keeps that decision. Nothing is edited in bulk
outside the sync, and nothing is removed.
