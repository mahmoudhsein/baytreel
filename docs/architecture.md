# BaytReel for agencies: architecture

Status: draft for review, Nov 30, 2026. No application code exists yet; this document is the plan the
code will follow. Decisions marked **Open** need an answer (from mahmoud or the pilot agency) before
the phase that depends on them.

## 1. What we are building

Three AI products for real-estate agencies in Lebanon, sold under the BaytReel brand and built on one
shared platform:

| Product | What it does for the agency | How it is sold |
| --- | --- | --- |
| **BaytReel Fix** | Finds and proposes fixes for problems in the listings the agency already publishes: wrong Sale/Rent tags, bad prices, messy titles, duplicates, stale listings. Staff approve, edit or reject every fix and export the approved ones. | One-time service, priced by listing count |
| **BaytReel Studio** | Creates new listings from agents' written or voice notes (Arabic and English; French words common in Lebanese notes are still understood), social posts and reels, and paperwork drafts. | Subscription (billing in Phase 4) |
| **BaytReel Assistant** | Answers leads in a web chat widget on the agency's site, later on its own WhatsApp number, understands Lebanese dialect and Arabizi, suggests matching listings and hands the lead to the right agent. | Subscription (billing in Phase 4) |

First pilot: **Confidence Real Estate** (about 8,595 live listings). The pilot sets the scale to
design for, not the design: nothing in the code is specific to one agency. Anything that differs
between agencies (listing source, REF format, price thresholds, routing, templates) is per-agency
configuration.

The demos in the project files show the intended output of each part and are the reference for
screens and prompts: `listing-audit` (Fix findings), `photo-check` (photo checks and duplicate
photos), `listing-writer-demo` (Studio listing writer), `social-studio` (posts, weekly plan),
`document-drafter` (paperwork).

### Principles

1. **Nothing changes silently.** AI and rules propose; a person approves. This holds for Fix, for
   Studio drafts and for anything sent to a lead that commits the agency (prices, availability,
   appointments).
2. **Multi-tenant from day one.** Every row that belongs to an agency carries `agency_id`, and every
   query is filtered by it.
3. **Portable.** Everything runs in Docker with only PostgreSQL and S3-compatible storage as
   dependencies, so a dedicated private deployment for one agency is the same images with different
   settings.
4. **Generic core, real-estate first.** The core speaks of *catalog items* ("listings") with a typed
   attribute bag defined per vertical. Only real estate is built now; nothing in the core should
   assume bedrooms or square metres.
5. **Same stack and habits as the existing BaytReel app** (`mahmoudhsein/homereel`), so code and
   lessons carry over.
6. **Official channels only.** WhatsApp through the Meta Cloud API, never unofficial libraries.
   Agency websites are read only with the agency's written permission.

## 2. Stack

Taken from `homereel`, with the additions this product needs.

| Layer | Choice | Notes |
| --- | --- | --- |
| API | ASP.NET Core minimal APIs, .NET 10 | Grouped by feature, as in homereel |
| Background work | .NET Worker host (same solution) | Runs the job queue, scraper and AI batch work |
| Database | PostgreSQL 17 + **pgvector** + `pg_trgm` + `unaccent` | EF Core (Npgsql), snake_case naming |
| Queue | PostgreSQL table with `FOR UPDATE SKIP LOCKED` | No extra broker to run or pay for |
| Object storage | S3 API: Cloudflare R2 in production, SeaweedFS locally (as homereel) | MinIO or any S3 store for private deployments |
| AI (text, vision) | Claude via the official `Anthropic` .NET SDK | Structured outputs, Message Batches for bulk Fix runs, prompt caching |
| Embeddings | Azure OpenAI `text-embedding-3-small` by default, behind `IEmbeddingProvider` so it can be swapped | See §7.3 |
| Speech | Azure AI Speech fast transcription (as homereel voice fill) | Voice notes in Studio and WhatsApp |
| Web | Vue 3 + Vite + TypeScript, vue-i18n, vue-router, Pinia | One app for all products; Arabic and English (no French); RTL |
| Browser video | Mediabunny / WebCodecs (as homereel) | Reels are rendered in the browser, not on the server |
| Email in | Postmark Inbound (recommended) or SendGrid Inbound Parse, via webhook | Behind `IInboundMailProvider` |
| Email out | Any provider with SMTP submission (`SmtpOtpSender`, `Email:*`) from BaytReel's own verified domain | Sign-in codes only (§4.2); provider chosen at deploy time (Resend, Azure Communication Services, Brevo, Amazon SES…) |
| WhatsApp | Meta WhatsApp Cloud API | Per-agency numbers for Assistant (§7.2); not used for sign-in since it moved to email (§4.2) |
| Hosting | Azure Container Apps (api + worker), Azure Database for PostgreSQL Flexible Server, Azure Container Registry | Default; App Service for Containers runs the same images if preferred (§10) |
| Observability | OpenTelemetry → Azure Monitor / Application Insights | No personal data in logs |
| Tests | xUnit + Testcontainers (Postgres with pgvector, SeaweedFS); Vitest | As homereel |

## 3. Repository layout

One monorepo. The top-level folders are the products, as decided; the web app lives in `web/` with
the same split inside it, so one build serves every product.

```
baytreel/
├── core/
│   ├── BaytReel.Core/            # shared domain + infrastructure (library)
│   ├── BaytReel.Api/             # HTTP host: composes core + enabled product modules
│   ├── BaytReel.Worker/          # background host: job queue, scheduler, scraper
│   └── BaytReel.Core.Tests/
├── fix/
│   ├── BaytReel.Fix/             # Fix module (library): checks orchestration, runs, review, export
│   └── BaytReel.Fix.Tests/
├── studio/
│   ├── BaytReel.Studio/          # inbound email, listing drafts, social, documents
│   └── BaytReel.Studio.Tests/
├── assistant/
│   ├── BaytReel.Assistant/       # messaging channels, conversations, matching, handoff
│   └── BaytReel.Assistant.Tests/
├── web/
│   └── src/
│       ├── core/                 # shell, sign-in, agency settings, listings browser, i18n
│       ├── fix/
│       ├── studio/
│       └── assistant/            # includes the embeddable chat widget (separate Vite entry)
├── deploy/
│   ├── docker/                   # Dockerfiles for api (with web build) and worker
│   ├── compose/                  # docker-compose for local dev and private deployments
│   └── azure/                    # setup scripts (as homereel infra/)
├── docs/
└── BaytReel.slnx
```

**Dependency rule:** product modules depend on `BaytReel.Core`; they never reference each other.
When one product needs another's data (Studio showing Fix findings for a draft, Assistant searching
listings), it goes through a Core service or a Core event. Each product module exposes one
`Add<Product>(services, config)` and one `Map<Product>Endpoints(app)` / `Register<Product>Jobs(...)`,
which the API and Worker hosts call. A private deployment can leave a product out entirely.

### Process model

Two container images built from the same solution:

- **api**: HTTP endpoints, webhooks (WhatsApp, inbound email), the web build in `wwwroot` (as
  homereel). Webhooks only verify, store and enqueue; they never call the AI inline.
- **worker**: runs jobs from the queue and the scheduler (nightly sync, cleanup, AI batches). Scales
  separately and can be restarted without dropping HTTP traffic.

```mermaid
flowchart LR
  subgraph Clients
    W[Agency staff<br/>web app]
    L[Lead on WhatsApp]
    C[Lead on web chat widget]
    M[Agent emails]
  end
  subgraph BaytReel
    API[api container]
    WK[worker container]
    PG[(PostgreSQL<br/>+ pgvector)]
    S3[(S3 storage<br/>R2 / SeaweedFS)]
  end
  Meta[Meta WhatsApp<br/>Cloud API]
  PM[Postmark Inbound]
  CL[Claude API]
  EMB[Embedding provider]
  SITE[Agency public website]

  W --> API
  C --> API
  L --> Meta --> API
  M --> PM --> API
  API --> PG
  API --> S3
  WK --> PG
  WK --> S3
  WK --> CL
  WK --> EMB
  WK --> Meta
  WK --> SITE
```

## 4. Core

### 4.1 Tenancy

- **Agency** is the tenant. Every tenant-owned table has `agency_id uuid not null`, indexed first in
  composite indexes.
- An `ITenantContext` is set per request (from the signed-in user's selected agency) and per job
  (from the job row). EF Core global query filters apply `agency_id = current` on every tenant
  entity; a test sweeps all entity types to make sure none is missing the filter.
- Inserts get `agency_id` from the context in `SaveChanges`, never from the request body.
- Another agency's resource answers **404**, not 403 (homereel rule).
- **Postgres row-level security from Phase 0**, as the real boundary; the EF filters are the
  convenience layer on top. Every tenant table has a policy `agency_id =
  current_setting('app.agency_id')::uuid`. The app connects as a role that does not own the tables
  and has no `BYPASSRLS`. A connection interceptor sets `app.agency_id` (and `app.user_id`) with
  `set_config` when EF opens a connection and clears it when EF closes it, which EF does around
  every operation; Npgsql also resets session state (`DISCARD ALL`) before a pooled connection is
  reused, so a pooled connection never carries one request's tenant into the next. (The
  transaction-local form was tried first: EF doesn't wrap every query in a transaction, and an extra
  statement in front of EF's batches breaks its row-count checks.) A query run with no tenant set
  returns no rows rather than all rows. Platform work that spans agencies (sign-in, scheduler, admin
  pages, cross-agency reports) uses a separate, narrowly used role (`baytreel_platform`), which has
  its own policies rather than `BYPASSRLS`.
- Jobs set their tenant explicitly from the job row before touching tenant data; a job with no
  tenant can only use the platform role.
- Unique constraints and indexes on tenant data include `agency_id` (for example
  `(agency_id, external_ref)`), and foreign keys between tenant tables are composite
  `(agency_id, id)` where practical, so a row can't point at another agency's row.
- A test suite signs in as two agencies and checks every tenant endpoint and table (via RLS with no
  EF filter) for leaks.
- Storage keys are prefixed `agencies/{agencyId}/...`.
- Platform admins (BaytReel staff) can switch into any agency for support; every such action is
  written to the audit log.

### 4.2 Accounts and sign-in

- **Email and password, with an agency code (decided Dec 7, 2026; replaces the emailed code for
  agency users).** The platform admin creates the agency (no users yet) and gets its code, four
  letters of its link name and six random characters without look-alikes (`AgencyCodes`, like
  `CEDA-7K4Q9M`; `agencies.sign_up_code`, unique). Each person at the agency creates their own
  account at `/sign-in` → "Create your account" with the code, their name, work email and a password
  (`POST /api/auth/sign-up`): they join as staff and are signed in. The code is typed in any case,
  spaces ignored; a wrong one answers `agency_code_invalid`. An email that already has an account
  joins a second agency only with that account's password (otherwise 409 `email_taken`), so a code
  never lets anyone take over an account; platform admins' and the demo's emails can never sign up.
  Sign-in is `POST /api/auth/sign-in` (email, password); a wrong password and an unknown email get
  the same 400 `invalid_credentials` and take as long (a dummy hash is checked). Five wrong passwords
  in a row lock password sign-in for 15 minutes (429 `sign_in_locked` with Retry-After, audited);
  everything under `/api/auth` is also limited per IP (`Otp:IpPermitLimit` per `Otp:IpWindow`).
  Passwords are 10 to 128 characters, hashed with PBKDF2-SHA256, 600,000 iterations, a 16-byte salt
  per password (`PasswordHasher`, `Auth:Password:*`; older hashes are upgraded at sign-in) and never
  logged. There is no email reset and no email service for agency users: someone who forgot their
  password asks BaytReel, and the admin's users panel gives a temporary password (12 characters,
  shown once, `POST /api/admin/agencies/{id}/users/{membershipId}/password`, ends their sessions,
  audited); they change it under Your account (`PUT /api/me/password`, current password needed).
  The admin can replace the code (`POST /api/admin/agencies/{id}/code`, audited without the code):
  the old one stops working and people already in keep their access. People who signed in with an
  emailed code before Dec 7 get a temporary password the same way; migration `PasswordSignIn` gave
  every existing agency a code. The staging demo signs in with its fixed code as the password.
- **Platform staff** (`Admin:Emails`) still sign in with a one-time code sent by email ("BaytReel
  staff: sign in with an email code" under the form), as below, and can set a password under Your
  account (no current one needed the first time) to use the password form instead. To sign in with no email
  service at all, set `Admin:BootstrapPassword` (env `Admin__BootstrapPassword`, a secret; `azure-secrets.ps1` asks
  for it): at API start `AdminPasswordBootstrap` gives it to every `Admin:Emails` address that has no password yet
  (creating the account), audited, never replacing an existing password; change it under Your account, then remove
  the setting. Codes go only to
  platform admins and the demo; any other address gets the same answer and no email.
- *Earlier (Dec 2026 to Dec 7):* sign-in with a one-time code sent by **email** (decided Dec 2026: agencies trust a work email
  more than a WhatsApp number, and staff already share work addresses). The flow is the one ported
  from homereel, with email as the channel: a 6-digit code, hashed (HMAC), single use, 5 minutes,
  5 attempts, rate-limited per address and per IP; no passwords. Addresses are normalized
  (`EmailAddress`: trimmed, lowercase, punycode domain, plain `local@domain.tld` only). The code goes
  out through `IOtpSender`: `SmtpOtpSender` (any SMTP provider, STARTTLS required outside
  development, sender on BaytReel's verified domain, a short English or Arabic message with no links
  or tracking) or the `Log` sender in Development. Without `Email:Host` the API still starts and
  every code answers `otp_delivery_failed`, so a new environment is usable (demo, open sessions)
  before its mail provider is set.
- **Only staff addresses get a code.** A code is emailed only to a platform admin in
  `Admin:Emails`; any other address gets the same 202 answer and the same resend limits but no
  email, so the form neither reveals who has an account nor sends mail to strangers. Platform admins
  and the demo get their account on first sign-in; everyone else creates theirs with an agency code.
- **User** (a sign-in email, name, language) ↔ **Membership** (user, agency, role) ↔ **Agency**. One
  person can belong to several agencies and picks one after sign-in. `users.phone_number` is kept
  (nullable, no longer used to sign in) only for accounts created by phone sign-in.
- **Moving people over from phone sign-in.** Migration `EmailSignIn` adds `users.email` (unique),
  makes `phone_number` optional and drops pending phone codes. Existing accounts keep their id,
  memberships, roles, sessions and history, but can't sign in again until they have an email: /admin
  shows "People to move to email sign-in" (`GET /api/admin/users/without-email`: name, number,
  agencies, last sign-in) and a platform admin types each person's work email
  (`PUT /api/admin/users/{id}/email`; only for accounts without one, refused when another account
  uses the address, audited as `admin.user_email_set` in each of the person's agencies). Sessions
  already open keep working until they expire, so nobody is signed out mid-day. Platform admins move
  by listing their emails in `Admin:Emails`; while their old account has no email, its number in
  `Admin:PhoneNumbers` (transition only, to be removed) keeps /admin open in sessions already signed
  in, so an admin can give their own account its email from that panel and keep its history. The staging demo agency is handed to the new `Demo:Email` by `DemoSeeder`
  (it recognises the agency it made by its `demo.agency_created` audit entry). Changing an existing
  sign-in email is not offered yet.
- **One role (Dec 7).** Every user of an agency is `staff` and can do everything the agency side
  offers: sync, review, approve (bulk too), export, comment, share posts. Fix is close to a
  one-time job and Studio needs no approval chain either, so the earlier `owner`, `manager` and
  `agent` roles were folded into `staff` (migration `OneStaffRoleAndUserLimit`). `viewer` is never
  stored on a membership: it is only a platform admin's read-only support view. If an agency later
  asks for a manager who approves, that role comes back as a second stored role, decided then.
- **Agent** profile per membership: display name, WhatsApp number for handoffs, areas they cover,
  and optionally the REF prefix(es) that identify their listings. The agency lists its agents with a **code** on the profile's
  Agents tab; a REF that starts with an agent's code (CD in CD143282) belongs to that agent (there is no
  REF pattern setting since Dec 16). Fix can split exports per agent and Assistant can route by listing
  owner (§7.4). Agencies whose REFs carry no meaning list no agents.
- **People join with the code; only the platform admin manages users.** The agency side has no team
  page and no "Add member". The admin's users panel on /admin (`/api/admin/agencies/{id}/users`:
  GET, PUT `{id}` to rename, DELETE `{id}` to remove and free the place, POST `{id}/password`)
  shows the code with Copy and New code, "N of limit users", and each user; every change is audited
  with `byPlatformAdmin`. BaytReel sends no invitation email: the admin shares the code (a link
  `/sign-in?code=…` opens the form with it filled in). No automated outbound messages beyond staff
  sign-in codes and Assistant templates.
- **User limit per agency.** The admin sets how many users an agency may have
  (`agencies.max_users`, `PUT /api/admin/agencies/{id}/users/limit`, null for no limit, audited as
  `admin.user_limit_set`; also settable when creating the agency). A sign-up past the limit is
  refused (409 `user_limit_reached`, no account is created), so the fourth person of a three-user
  agency can't get in; the agency row is locked during sign-up so two people can't both take the
  last place. The limit can't go below the users there are (409 `user_limit_below_users`); removing
  someone frees their place. The admin's agency table shows users as "2 / 3". The count may later
  set the subscription price; no pricing is built for it yet.
*One agency per user (Dec 9):* every user belongs to exactly one agency, set at sign-up by the
agency code, so there is no choose-agency screen or agency switcher for staff: after sign-in they go
straight to their own agency. Signing up with a second agency's code for an account that already has an
agency is refused (409 `belongs_to_another_agency`). The API still takes the agency from `X-Agency-Id` and
checks the membership. Platform admins' support views (one per agency, read-only) are unchanged.

### 4.3 Products and limits

- `agency_products (agency_id, product, enabled, plan, limits jsonb, starts_at, ends_at)`.
- Endpoints of a product are behind `.RequireProduct(Product.Fix)`; disabled products answer 404 and
  are hidden in the web app.
- Limits (listings per Fix run, emails per month, conversations per month, AI budget) are read from
  `limits` with defaults per plan. Billing itself is Phase 4; usage is metered from Phase 0 so
  pricing can be based on real numbers.

### 4.3a Agency profile

Structured settings each product reads, so generated content sounds like the agency instead of
being rediscovered by the AI every time (no RAG system; plain settings and templates):

- Brand: display names (ar/en), logo, colours, branded photo frame for covers.
- Voice: tone (formal / friendly), preferred terms and words to avoid, default languages per
  channel, emoji yes/no, standard disclaimer and commission wording.
- Contacts: office phones, WhatsApp link, address line, website, social accounts.
- Templates: social post templates, document templates (§6.3), agent codes (§4.2).
- Rules: price thresholds and other per-agency check settings (§4.8).

Prompts receive the relevant part of the profile (cached as part of the system prompt). Phase 0
creates the table with details (names, colour, contacts) and agents; Studio fills in voice and templates.

### 4.4 Listings (catalog items)

The shared model every product reads and writes.

| Table | Purpose |
| --- | --- |
| `listings` | One row per catalog item, the agency's single view of it whichever sources it came from: `agency_id`, `vertical` (`real_estate`), `ref` (agency's REF, e.g. `CD143282`), `status` (`active`, `possibly_removed`, `removed`, `draft`), `deal_type` (`sale`, `rent`), `category`, `title`, `description`, `price_amount`, `price_currency` (USD), `price_period`, `location` (area/district/governorate text + optional `area_id`), `attributes jsonb`, `content_hash`, `first_seen_at`, `last_seen_at`, `embedding vector` (filled only once Assistant is enabled) |
| `source_listings` | One row per listing per source: `agency_id`, `source_id`, `external_id` (the source's own key: URL, CRM id, file row REF), `listing_id`, `source_url`, `raw_hash`, `last_seen_at`, `missing_since`. Unique on `(agency_id, source_id, external_id)`. The same unit on the website and in a CSV becomes two source rows pointing at one listing (matched by REF, or linked by staff) |
| `listing_versions` | Every change: previous and new snapshot + diff, `changed_at`, `actor_type` (`sync`, `import`, `staff`, `ai_draft_approved`), `actor_user_id`, `source_id`, `fix_proposal_id` / `studio_draft_id` when the change came from one. Answers "who changed this price, and why?" and lets Fix show "before" and verify that an approved fix went live |
| `listing_photos` | URL/storage key, order, size, perceptual hashes (pHash/dHash), quality scores |
| `listing_translations` | Title/description per language (`ar`, `en`), with origin (`source`, `ai`, `edited`) |
| `listing_tags` | Controlled-vocabulary tags (§4.9) with `source` and `confidence` |
| `areas` | Lebanese locations: governorate › district › area, with Arabic and English names and spelling variants (Arabizi, French-style transliterations, used only for matching). Seeded and curated; used by checks, search and Assistant |

**Vertical schema.** `attributes` is validated against a per-vertical definition registered in code
(`IVerticalDefinition`): field names, types, units, allowed values, which fields a title is built
from, and which rules apply. Real estate defines `property_type`, `bedrooms`, `bathrooms`,
`size_sqm`, `land_sqm`, `floor`, `condition`, `furnished`, `payment_terms`, etc. Hot filter fields
(bedrooms, size) get expression indexes on the jsonb. A future vertical (cars, for example) adds a
definition, not a migration of the core.

Personal data (owner name and phone) is never stored from scraped pages and never sent to the AI
(homereel rule).

### 4.5 Listing sources and the nightly sync

Each agency has one or more `listing_sources`, all behind one `IListingSource` interface that yields
raw listings; everything after that (mapping, versions, checks) is shared. Which source an agency
uses is configuration, so onboarding a new agency should not need code in the common case.

**The default is the agency's own website**, because it needs nothing from the agency: no export, no
IT contact, no CRM access, only written permission to read the public pages. That is what Fix runs on,
and what makes a Fix quote possible before the agency has done any work. The other sources are
options for agencies that prefer or need them:

- `website` (default, Phase 0): reads the agency's public listing pages. A **generic adapter**
  configured per agency (sitemap or listing-index URL, CSS/JSON selectors for each field, REF
  pattern) covers most sites; a coded `ISiteAdapter` is written only for a website platform the
  generic one can't handle, and then serves every agency on that platform. Prefer the site's sitemap
  or JSON endpoints over HTML.
- `file`: an uploaded file of the agency's listings. *Built in Phase 0:* the BaytReel import format
  ([listing-import-format.md](listing-import-format.md), JSON Lines with a header saying whether the
  file holds the whole source), uploaded by a platform admin on `/admin` through a pre-signed URL
  and synced when the admin presses Sync now (uploading only stores it; no nightly schedule). The pilot agency was fed this way
  (the pilot render reader, `tools/render-reader`, outside the platform, read the site and `export.mjs`
  wrote the import file) until website syncs could render JavaScript sites (Dec 3). Phase 1 adds CSV or XLSX
  upload (a CRM or spreadsheet export) for an agency without a readable website or one that prefers
  to send its data: a column-mapping screen maps the agency's columns to the vertical schema once,
  the mapping is saved and reused, and the result goes through the same file source.
- `api`: the agency's own listings API. *Decided Dec 3:* the first choice when an agency gives one,
  then the website, then a file. A platform admin enters only the API's address and key; the key is
  stored encrypted (Data Protection, key ring in `core.data_protection_keys`, platform role only)
  and never returned, logged or sent to the AI. On the first Sync now `ApiMapDetector` works out the
  rest: it tries the key in the usual places (`apikey`, `x-api-key`, bearer, ... header or query) with
  a GET, then a POST, until the answer is JSON with a list; the AI (`core.detect_api_map`) proposes
  where the items and ids are, how pages are asked for (query parameter or body path) and which JSON
  path holds each field, and, when items lack the description or photos, a per-listing record
  address (`core.detect_api_detail_fields` then maps that record). Code checks each proposal against
  real answers (page 2 must bring other ids; a path must read a value on the samples; paths through
  agent, owner, user or contact properties are refused) and the answers go to the AI with those
  properties removed and phone numbers and emails masked (`ApiRedaction`). `ApiSource` then pages
  through the list politely (1 s between calls) and fetches each record. The pilot's API lists 50
  listings per call: about 10 minutes for the list, plus one call per listing for its record.
  A CRM product's connector (internal notes, owner-side status, Studio pushing listings back) and
  XML/CSV feeds are later.
- `manual`: listings created in Studio (new listings arrive through the agency's email inbox or
  notes, §6.1, not through a listing source).

An agency can combine sources; listings are matched by REF across them.

Sync job (nightly per scheduled source, on each upload for `file`, plus on demand):

1. Fetch: for `website`, enumerate listing URLs and fetch politely (per-host concurrency 1 to 2,
   delay, honest User-Agent, honour robots.txt, back off on errors), with the agency's written
   permission on file. For `feed` and `file`, read the rows. A file whose header says it isn't
   complete (a sample), or that holds fewer rows than its header announced, makes the run incomplete;
   rows the producer couldn't read count as failed pages.
2. Map to the vertical schema; store the raw page, feed or file in object storage for 30 days for
   debugging. Rows that fail mapping are listed on the source's page, not silently dropped.
3. Upsert `source_listings` by `(agency_id, source_id, external_id)` and the linked listing;
   `content_hash` decides whether a new version is written.
4. **Completeness check** before anything is treated as gone. A run is *complete* only if: it
   finished without fatal errors, the share of failed pages is under a threshold (default 2%), the
   number of listings found is within a band of the previous complete run (default ±10%, or
   ±50 listings), and the share of listings missing key fields hasn't jumped (a sign the site's
   layout changed). An incomplete run updates what it saw and changes nothing else, and alerts the
   platform admin.
5. Removal: a listing missing from 2 consecutive *complete* runs becomes `possibly_removed`; it
   becomes `removed` only after a third complete run or when staff confirm. A failed or partial
   sync is never evidence that a listing was removed.
6. For new or changed listings, enqueue photo fingerprinting and the shared checks (§4.8), plus
   tagging and embeddings for products that use them (§4.9). Unchanged listings cost nothing.
7. Record a `sync_runs` row.

*Since Dec 3:* a long sync survives a restart. When the worker stops mid-run (a deploy, a crash), the
run stays `running` and the job's next attempt goes on with the same run: listings it already stored
(seen since the run started) aren't fetched again, and discovery goes on from a checkpoint
(`discovery.json` next to the run's raw pages: the listing links found so far and the next list page,
saved every 10 list pages and when discovery ends). A new sync job still closes an old running run as
`interrupted`. Sitemaps nested inside a plain sitemap (a "sitemap" entry in a urlset) are followed.
Fields a site shows only on its list cards (often Sale or Rent) are read from the card around each
listing link (`cardFields`, proposed by the AI from two sample cards and kept only when they read
something); the page's own value wins. REFs are stored without the labels sites put around them
("Ref:", "REF#", "#", "Reference No.", "المرجع:").

*Since Dec 4:* details a site shows as label/value rows that appear only when filled ("Floor 1", "Parking
Spaces 2"), or as icons a listing may lack (a shop shows no bedrooms icon), are read by their label, never
by position: a selector with `label` matches every row and reads the one starting with that label (an
icon's alt text counts as its label). Read by position, a missing row shifted the rest (a shop's bathrooms
read as bedrooms, a REF as a parking count). The detector also reads the search filters on the site's list
page (`SearchForm`: the part of the page holding most of its form controls) and has the AI name the
vertical attributes they cover (`searchFields` in the map, e.g. floor, furnished, size); a searchable
detail that none of the three sample pages shows is still read when it is a label row like the others.
Filters hidden behind a "More filters" button aren't seen. `ReaderMapDetector.MapVersion` is 3, so maps
made earlier are worked out again at the next sync.

A website source records the agency's permission (`permission_note`); without it the sync refuses to
read the site. *Since Dec 3:* a platform admin adds a website by its address alone. Adding it is the
admin's confirmation that the agency agreed to have it read, and that is what is recorded. The source
starts with only its base URL and hosts; there is no reader setup in the UI. When Sync now finds a
website without a reader map (discovery, listing URL pattern, field selectors), `ReaderMapDetector`
works one out before reading: it reads robots.txt, the sitemap and the home page's links, asks the AI
(task `core.detect_listing_pages`) which links are listing pages and where they are listed, checks that
at least three links match, then sends up to two sample listing pages, stripped of scripts and markup
and with phone numbers, emails and WhatsApp links redacted, to `core.detect_listing_fields` for CSS
selectors. Code keeps only field names BaytReel knows and selectors that read a value on a sample, and
needs a title or REF. The map is saved on the source (`readerDetectedBy: "ai"`) and the same run reads
the listings. If it can't be worked out, the run is incomplete with `fatal:reader_<reason>` (or
`fatal:ai_budget_exceeded` / `fatal:ai_unavailable`). A home page that can't be read is told apart from
one without links: `reader_home_unreadable` (read plainly) or `reader_render_<code>` (in the browser, for
example `reader_render_timeout`), against `reader_no_links`; the admin page shows each reason as a
sentence. A detected map whose index or sitemap is gone,
or that reads no listings, is dropped so the next sync works it out again. Sites that render listings
only with JavaScript are read in a headless browser (see "Sites that need JavaScript" below). Sources are
read when an admin presses Sync now; a nightly schedule is created only when one is asked for
(`nightlyHourUtc` on the API, no longer in the form), since a Fix cleanup reads the site once.
Verification by later syncs (§5, step 6) then means pressing Sync now again after the agency applies
the export. Removal counts a run as missing a listing only when every
source of that listing missed it.

**Source health.** Each source shows on the agency's settings page and the admin page: last
complete sync, listings expected (previous complete run) vs found, failed pages with URLs, missing
fields per field, mapping errors, duration, and a *layout change* flag when field-extraction rates
drop sharply. A source whose last complete run is older than 3 days is marked unhealthy, and Fix
runs refuse to start on an unhealthy source.

*Admin page (built in Phase 0):* `/admin` in the web app, for platform admins only (others get
"not found"). Tabs: agencies (create one with its owner, turn products on or off, active listings
and open findings), sources (health of every agency's sources from `GET /api/admin/sources`,
"sync now" for the first sync, add a website source with its reader settings as JSON), failed and
dead jobs (retry), and this month's AI usage per agency. "Support view" on an agency row opens
support impersonation (§9): the admin gives a reason, then sends `X-Agency-Id` for that agency and
is treated as a viewer for an hour (`Impersonation:Lifetime`), while a banner names the agency.
Several agencies can be open at once (one view per agency); the side menu lists them to switch
between or end each one.

**Fetching safely.** The website fetcher is an outbound boundary, so it is locked down against
SSRF: only `http(s)` on ports 80/443, only hosts on the source's allow-list (the agency's domains and
its image CDN), DNS resolved and checked against private, loopback, link-local and metadata ranges
before connecting (and again on every redirect, max 5), response size and time limits, no cookies or
credentials sent. Agency-provided feed URLs go through the same fetcher. Sites that block automated
reading are handled per case (ask the agency for a CSV or feed).

**Sites that need JavaScript.** *Decided Dec 3:* website syncs read them directly, so an admin only
enters the address and presses Sync now (no file export or upload). The worker runs a headless
Chromium (`BrowserPageRenderer`, Microsoft.Playwright; the API host has none, `NoPageRenderer`).
When reading a site plainly finds no listings, `ReaderMapDetector` reads it again with its pages
rendered and saves `render: true` in the map; `WebsiteSource` then opens index and listing pages in
the browser, while robots.txt and sitemaps are still fetched plainly. The browser makes no
connection of its own: every request a page makes is intercepted and fetched by `SafeFetcher`
(`SendForPageAsync`), so the address checks, size and time limits apply. The page itself must be on
the source's allowed hosts; its scripts, styles and data calls (GET, or a POST of search filters up
to 16 KB) may go to any public host, since such sites load listings from their own API or CDN, with
the page's headers passed on and no cookies. Images, fonts, media, frames and known trackers are
never fetched. An index address without "{page}" whose site pages with buttons (no links to
follow) is tried as `?page=2` (or `&page=2`, `/page/2`); the first form that shows new listings is
used for the following pages. A page counts as drawn when no request of its own is in flight and its links have
stayed the same for 2.5 s (at most 15 s after the network first goes quiet): single-page apps often
load their filters first and ask for the listings a second or more later, which on a slow worker
passes for "network idle" (the pilot site's first rendered sync on staging read only its menu that way).
One page renders at a time (`Render:MaxPages`); the staging worker has 0.5 CPU and
1 GiB for it. A rendered read is slow (a few seconds per page on top of the polite delay; the
pilot's ~8,600 listings take most of a day).

The first full sync of ~8,600 listings with photos is a backfill job, rate-limited so it spreads over
a night or two.

### 4.6 Job queue

A `jobs` table in Postgres, used by every module:

- Columns: `id`, `agency_id` (nullable for platform jobs), `type`, `payload jsonb`, `status`
  (`queued`, `running`, `done`, `failed`, `dead`), `priority`, `run_after`, `attempts`,
  `max_attempts`, `locked_by`, `locked_until`, `idempotency_key` (unique), `last_error`, timestamps.
- Workers claim with `SELECT … FOR UPDATE SKIP LOCKED` ordered by priority and `run_after`, holding a
  lease (`locked_until`) that they renew; expired leases are reclaimed.
- Retries with exponential backoff and jitter; after `max_attempts` the job is `dead` and shows on
  the admin page.
- **Fairness:** a per-agency concurrency cap so one agency's 8,000-listing Fix run cannot starve
  another agency's WhatsApp replies. Interactive work (lead replies, Studio drafts) runs at higher
  priority than bulk work and doesn't count toward the cap. The cap is soft (two workers claiming at
  the same moment can both pass it), which is enough for fairness.
- `failed` means the handler reported that retrying cannot help (`PermanentJobFailureException`);
  `dead` means the attempts ran out. Both show on the admin page, which can put them back in the
  queue; they move to the archive after 30 days.
- The app role may only insert and read its agency's jobs (enqueuing joins the caller's
  transaction); claiming and status changes are done by the worker as the platform role. A worker
  only claims job types it has a handler for.
- Scheduled work (nightly sync, cleanups) is a `schedules` table read by the worker, which enqueues
  jobs with an idempotency key per period so restarts never double-run.
- Handlers are `IJobHandler<TPayload>` registered by each module. Tests run handlers directly.
- Idle workers poll every few seconds; `LISTEN/NOTIFY` is only an optimisation that wakes them
  sooner, since notifications are lost if no worker is listening.
- A partial index on `(priority, run_after) WHERE status = 'queued'` keeps claiming fast; finished
  jobs move to `jobs_archive` after 7 days. Table partitioning is not needed at our volume.

### 4.7 AI service

All model calls go through Core's `IAiService`; no module talks to the SDK directly.

- **Named tasks** (`fix.check_listing`, `studio.write_listing`, `assistant.understand`,
  `assistant.reply`, `core.tag_features`, ...), each with: prompt version, model, effort, output
  schema (structured outputs, as homereel voice fill), max tokens. Model choice per task is
  configuration, so we can move tasks between Claude tiers by cost and quality (for example the
  smallest current model for tagging and intent, a mid-tier model for writing and checks).
- **Cost caps per agency.** Before a call, the service estimates cost and checks the agency's monthly
  budget (`agency_products.limits.ai_budget_usd`); a soft cap warns managers, a hard cap stops bulk
  work and keeps only interactive work (Assistant replies) running until a lower emergency limit.
  After the call, a row goes to the `ai_calls` ledger: agency, product, task, provider, model,
  prompt version, input / output / cached tokens, duration, estimated and actual cost, batch or
  not, success or failure (with error code), related entity (listing, run, conversation) and job id.
  This is the basis for knowing which features make money. Prices per model live in config.
- **Bulk work uses the Message Batches API** (Fix runs, backfill tagging): about half the price,
  results within hours, which suits a one-time service.
- **Prompt caching** for long, stable system prompts (Lebanese real-estate glossary, area list,
  vertical schema).
- **Validation after the model:** every structured answer is checked by code (the vertical schema,
  rules), and values that would be rejected are dropped, as homereel's `ListingSuggestions.Clean`.
- **Privacy:** no owner contact data, no lead phone numbers in prompts; leads are referred to by a
  conversation-local id. Prompts and answers are kept 30 days for debugging, then only the usage row
  remains. Private deployments can disable retention entirely. (Phase 0 stores no prompt or answer
  content at all; the 30-day store comes when there is something to debug.)
- **Untrusted content.** Listing descriptions, scraped pages, emails, attachments and lead messages
  are data, never instructions. Prompts put them inside clearly delimited blocks and say so; the
  output is structured and validated, so injected text can at worst produce a wrong suggestion that
  a person reviews, not an action. No AI task has tools that change data or send messages; the
  Assistant's reply is checked so that every listing, price and link in it comes from the search
  result (§7.3).
- Tests replace `IAiService` with a fake that returns canned structured answers.
- Prompt changes are versioned in code, and each task has a small evaluation set (real, anonymised
  examples from the pilot) run on demand before switching prompt or model.


**Platform cost monitoring (Admin → Usage).** A selected UTC calendar month shows estimated
AI ledger cost by agency, product, task, provider, model and batch mode, with failures, budget
refusals and recorded token counts. The existing agency-level total remains available. Staff can
record actual provider charges in USD in the platform-only `core.provider_costs` table, keyed by
month and provider/service, with an audit entry on editing or clearing an amount. Missing amounts
are unknown, and a recorded zero is distinct from unknown. The recorded total never adds AI
estimates to the actual Anthropic amount; it is incomplete until every provider row is recorded.
Only BaytReel-paid Meta charges belong in that total.

Separate, read-only platform-admin aggregates over existing module records show usage indicators
(e.g. transcribed notes, recorded outbound lead messages and their template subset, published social
posts, current stored connection IDs and currently tracked Studio upload bytes). These estimates of
activity are not provider billing quantities; they omit unrecorded or deleted activity, retries and
audio duration and do not measure R2 GB-month. Current snapshots are labelled separately from
historical monthly activity. Platform staff read aggregate results only through an admin endpoint;
product modules retain ownership of their tables and their existing tenant isolation. This monitoring
does not call external billing APIs or incur extra model calls, and does not change review or AI budgets.

**AI provider alerts.** Anthropic credit/payment rejections on model calls and batch submissions/results
are recorded as `provider_billing` in the existing ledger (not as an agency budget refusal).
Credential rejections (HTTP 401 or a typed batch authentication error) are recorded separately as
`provider_authentication`, covering expired, revoked or otherwise invalid API keys.
A platform-only `GET /api/admin/ai-provider-alerts` groups these by provider and error code over the
last 24 hours, with the latest recorded failure and any later successful non-batch call. Signed-in
platform staff see an automatically refreshed banner outside agency support views (and on admin pages);
ordinary agency users keep their existing friendly errors. The backend also logs a stable
`AI provider billing rejection` or `AI provider authentication rejection` error without prompts or
provider bodies, so external Azure Monitor notifications can be configured separately. There is no
provider balance polling, proactive key-expiry lookup, automatic payment/key rotation, or additional
email/SMS delivery.

### 4.8 Shared listing checks

Used by Fix (existing listings), Studio (new drafts before approval) and the nightly sync. A check
produces **findings**:

`finding (listing_id, check_code, kind, severity [serious|missing|polish], field, current_value,
suggested_value, explanation (ar/en), evidence, confidence, source [rule|ai], check_version)`

**One list for staff.** Rules and the AI review feed one list of findings per listing. Agency staff never
see two engines and never choose a step: one **Run** button starts the rule checks and the AI review together,
a finding shows only its label text with a short plain reason ("The text says 8th floor, but the floor field says
2"), and it has one of two actions, derived from the finding (`findingAction` in the web app, `?action=` on the
queue): **Fix** when BaytReel knows the right value (a suggested value is stored, apply it) and **Check** when a
person must look (`verify`, or no suggested value; never a pre-filled guess). The review home has three tabs by certainty
(Sure fixes, Likely fixes, Needs checking; `reviewTab`: proven fix, probable fix, nothing to apply), and groups that
need a choice between listings (duplicates) open a side-by-side view instead of an approve-all. No badge, section,
filter or word on a staff screen says "AI" or "rule", and `kind`, `source` and `check_code` stay internal (the support
view and the admin screens may use them). `kind` below is how the system decides what can be bulk-approved and
how a finding is stored, not something staff are shown:

- **confirmed**: a deterministic rule proves an inconsistency (same REF twice; title says rent,
  field says sale and the price fits rent). Usually has a suggested value; eligible for bulk approve.
- **likely**: the AI or a statistical rule suspects a problem (price outlier, description and fields
  disagree). Has a suggestion where one can be derived. Reviewed one by one until the reviewers have
  decided a sample of that check (20 one-by-one decisions, at least 90% approved as suggested); then
  the check's likely findings that carry a suggestion can be bulk-approved too (`BulkPolicy`).
- **verify**: the system can't know the right value and asks a person to check (old listing still
  active: "possibly outdated, verify availability"). No suggested value; never marks anything sold
  or removed by itself.

Two kinds of checks, run in this order:

1. **Rules** (deterministic, free, instant), each a class implementing `IListingRule` for a
   vertical. Real-estate rules for Phase 1:
   - *Deal type vs price*: a "sale" priced like a monthly rent, or a "rent" priced like a sale, using
     thresholds per category and the agency's own price distribution (e.g. sale < $15,000 or rent
     > $15,000/month is suspicious; defaults per category, adjustable per agency, and checked against the agency's own price distribution).
   - *Price is per m²*: sale price in the hundreds or low thousands while size is known and
     price ÷ size is far below the area's median price per m² but price itself sits in the usual
     per-m² range.
   - *Price is an instalment or down payment*: price far below the area/category median and the
     description mentions instalments, down payment, monthly payments (English, Arabic, the French words common in Lebanese listings,
     Arabizi keyword lists).
   - *Price outlier*: price per m² outside a robust range (median ± k·MAD) for area × category ×
     deal type, computed nightly from the agency's listings, and at least 4 times the median or at
     most a quarter of it (`OutlierMinRatio`): an extra zero, a price per m² or a yearly rent, not an
     upmarket unit that merely costs more than its neighbours.
   - *Missing key fields* for the category (size, bedrooms for apartments, price, and the floor for
     units inside a building: apartments, offices, shops and similar, never land or villas). A floor
     the description states plainly for the unit ("3rd floor", "first floor", "الطابق الأول") becomes
     a `likely` suggestion, leaving out lines about parking, storage or the building ("parking in the
     basement and ground floor", "one apartment per floor"); otherwise the agency is asked. A missing
     condition is not asked for (the title-vs-details check below compares it when both state it).
   - *Title format*: slash-separated keyword lists, all caps, repeated words, REF inside the title,
     mixed scripts; the suggested title is built from facts by the vertical's title template (as in
     the listing-writer demo). Without a deal type (common for website listings) it leaves out
     "for sale/rent" unless the title itself says one, and a category outside the vertical's types is
     used as written, so such listings still get a suggestion. A habit at least half of the agency's
     titles share (keyword lists, the REF in every title) is its house style and isn't raised per
     listing (`HouseStyleShare`); "repeated words" means a word written twice in a row.
   - *Possibly outdated* (`verify`): listed longer ago than the agency's setting while still active,
     or the description mentions a past date or "available from" in the past. The age is the agency's
     own choice, in months (`AgencyProfile.OutdatedAfterMonths`, Settings → Rules; default 6, 0 turns
     the check off).
   - *Exact duplicate*: same normalised REF twice.
   - *Text rules from reading the listing* (Dec 7, `RealEstateTextRules.cs`). A prototype review
     found many issues by reading listings alone, so they are rules, not AI: *size format*
     ("200sqm", "160SQM" → "200 m²", `confirmed`); *known typos* (a word list: "paint houses" →
     "penthouses", "appartment", "sea veiw", `confirmed`); (no contact-in-text check: phone numbers and commission wording in a description are the agency's choice); *title vs details* (title says "under construction" while condition is ready,
     furnished vs unfurnished, bedrooms, `verify`); *vague location* ("Other in Batroun": `likely`
     with the agency's own area when the text names exactly one in that region, else `verify`);
     *starting price* ("starting from", "ابتداءً من": the price is not this unit's, `verify`);
     *English/Arabic mismatch* (bedrooms, size or price differ between the two texts, `verify`);
     (no photo-label check: a site's photo `alt` is hidden text visitors never see, so staff are not shown it as
     a finding). Part-of-field findings (`params.part`) replace or
     remove only the quoted text, and the export says so. Website syncs keep each photo's `alt`
     as its caption (`listing_photos.caption`). *Shared cover photo* v2 also flags a cover whose
     file name is a banner or logo ("OLX SALE", watermark) and suggests the first photo that is
     neither shared nor a banner. Meaning differences between the English and Arabic texts are left
     to the AI review.
   *Text against fields (seven rules, from the AI review test of Dec 9: 91 findings only the AI raised on 506
   listings, over half about the area):* `area_vs_text` (the size field against the living area the text states;
   under 3% is rounding; a field that equals the sum of the areas named, apartment and terrace, is fine; always
   `verify`, never a suggested number), `counts_vs_text` (bedrooms in the description, bathrooms in the title or
   description, English and Arabic, `verify`), `location_vs_title` (the place after "in" in the title against the
   location field, with an alias list and spelling variants within two edits treated as the same place,
   `verify`), `type_vs_title` (house, villa, duplex, office, restaurant, land ... in the title against the type
   field, with the vertical's consistent kinds allowed, `verify`), `price_vs_text` ("Price: USD 240,000" against
   the price, 2% tolerance, a rent's other period and instalment texts left out, `verify`), `detail_in_text`
   (land area, parking spaces, furnishing the text states for an empty field the agency's listings carry:
   `likely` with the value) and a wider `known_typo` (letter swaps such as "apartmnet" found against a word
   list, more Arabic title mistakes; only swaps, since a word one letter off can be another word).
   The small style, spelling and contact notes (severity `polish`) are folded into one group on the review home
   so they don't bury the real problems.
2. **AI review** (`fix.check_listing`): reads title, fields and description together and reports
   disagreements (description says 3 bedrooms, field says 2), missing details stated in the text,
   wrong category, typos and quality, in the shape of the listing-audit demo. It receives the rule
   findings so it does not repeat them. Prompt v2: differences under 2% (size, price) are dropped; a size
   mismatch is never suggested when the text also names a terrace, garden, basement, roof or a total (the
   finding becomes `verify` with no value); a place spelled another way the site also uses ("Broummana") is dropped.
   Since the seven rules above cover what the AI found most often, it is mostly a back-up for odd cases.

*AI review built in Phase 1 (`fix/BaytReel.Fix/AiReview`):* anyone in the agency presses the one Run button on
the review home (`POST /api/fix/ai-review`, which also enqueues `core.check_listings` so the rules run at once;
optionally a sample of N listings, not offered in the screen; `GET` shows the latest run). The worker
(`fix.submit_ai_review`) picks the active listings not yet reviewed unchanged with the current prompt
(`fix.ai_reviewed_listings` keeps each listing's content hash) and sends them through
`IAiService.SubmitBatchAsync` as one Message Batch per vertical; the budget is checked for the whole
batch at batch price (`Ai:BatchPriceRatio`). `fix.collect_ai_review` checks the batch with a growing
wait (1, 2, 4 ... 30 minutes, up to about a day and a half), reads the results (one `ai_calls` row per
listing, written once even if read again) and keeps only issues that pass code checks
(`ListingReviewRules`): the quote must be in the listing's title or description, the field must exist,
the value must be one the vertical accepts, a number must be written in the quote, a "missing" field
must be empty, a typo fix must change only a few letters, and fields an open rule finding already covers
are left out (a field is covered by any rule finding that is open, accepted or rejected, for that listing). What survives becomes `likely` findings (`ai_mismatch`, `ai_missing_detail`, `ai_typo`,
source `ai`, the quote in `params`), reconciled per reviewed listing like rule findings: still found
stays, no longer found is resolved, rejected or accepted is never raised again. The task is
`fix.check_listing`. A selective second reader (`fix.second_review`) checks serious conflicts, uncertain findings and missing key property facts; clear low-risk findings skip that paid round. A disagreement removes the finding; an unsure verdict leaves a manual check with no suggested edit. No new third-round recheck is submitted; previously submitted rechecks can finish. Its prompt gets field names and allowed values in the task text and the listing's
own content in data blocks. A more specific kind is not a mismatch: the vertical says which values of its
kind attribute are consistent (`VerticalDefinition.Consistent`; real estate: a duplex, triplex,
penthouse, studio or loft is an apartment), so "apartment" vs a text saying "Duplex" is dropped, for the
type and the category alike; near-duplicates use the same rule. A rent's price for another period isn't a
mismatch either: when the text's figure is twelve times the field's (or the quote names another period:
yearly, annual, per year, سنوي, monthly, شهري), the price is left alone, and when neither the listing nor the
quote states the period a `verify` finding `ai_rent_period` asks a person to state it (no suggested value). Only fields
the agency's listings can have are asked for (`FieldsInUse`): the optional fields (attributes, photos) some listing
of the agency has, plus the search filters of its website that its reader can read (`searchFields`). A listing
without a floor drops out of a visitor's Floor search, so the floor is asked for even when no listing has one
yet; a detail the site neither shows nor filters by (a view, on a site without one) gets no missing-field rule
finding and no AI missing-detail finding, and open AI missing-detail findings for such fields are resolved at the
start of the next AI review. The queue API still tags listings the AI
review has read and filters by it (`aiReviewed`); the staff screens no longer show that. The queue filters by
what to do: `GET /api/fix/queue?action=fix|check` (fix: not `verify` and with a suggested value; check: the rest).

**Near-duplicates** are a separate step (they compare listings, not one listing):

- Candidates without embeddings: listings in the same area, category and deal type with similar
  size and price (a blocked self-join), plus photo perceptual-hash matches (from photo-check: same
  photo used in two listings), plus `pg_trgm` similarity of titles/descriptions. Embedding similarity
  can be added later as another candidate source if this misses too much.
- Then a structured comparison: same area, same category and deal type, size within 5%, bedrooms
  equal, price within 10%, floor equal if known. A score combines these; pairs above a threshold
  become a duplicate group (union-find), shown to the reviewer to choose which listing to keep.
- Candidates that are genuinely different units in the same building (same photos of the lobby,
  different floors) are why this is never automatic.

*Built in Phase 1 (`Checks/NearDuplicates.cs`, rule `near_duplicate`, `likely`):* generic for any
vertical, which names the attributes two listings of the same item can't disagree on
(`DuplicateMatchAttributes`; real estate: type, bedrooms, bathrooms, floor) and its size attribute.
*Since Dec 4:* a pair matched on facts alone is dropped when both describe themselves in their own words (under
60% of three-word phrases in common once lines three or more listings share are set aside) and they share no
photo: in a busy area two 2-bedroom flats at the same rent are often two flats.
Two active listings pair up when nothing both state disagrees (deal type, those attributes, size
within 5%), their REFs differ (same REF is the exact-duplicate rule), and either their facts agree
(same area, category and deal type, price within 10%, size known on both, at least one match
attribute known on both), or they share two or more photo files that fewer than 5 listings use, or
their descriptions are the same once case and punctuation are ignored (80+ characters). Pairs join
into groups (union-find); groups over 10 listings are a project's identical units, not raised. Each
listing in a group gets a finding whose fingerprint includes the group key (a hash of its members),
so a changed group is a new finding and a decided group is not raised again. Photo perceptual
hashes and title trigrams are later candidate sources. Thresholds are `Checks:*` options.

Each check has a version; changing a rule creates new findings on the next run, never rewrites old
ones.

*Built in Phase 0 (`core/BaytReel.Core/Checks`, real-estate rules in `Verticals/RealEstate/Rules`):*
the rules above (near-duplicates came in Phase 1, see above), plus two the pilot sample asked for: *REF mismatch* (the
title's "REF #…" differs from the listing's REF, `confirmed`) and *shared cover photo* (a first photo
used by 5+ active listings is a template image such as a portal banner, `likely`). `CheckRunner`
(job `core.check_listings`, enqueued after every sync that read listings) builds the agency-wide
statistics once (REF counts, cover use, median and 1.4826·MAD of price per size unit per area ×
category × deal type, groups under 8 listings give none) and reconciles findings by fingerprint
(code, version, field, suggestion): the same finding stays open with fresh numbers, one no longer
produced is `resolved`, and one a reviewer rejected or accepted is not raised again. The
explanation is not stored as text: a finding carries `params` and the web app renders
`checks.{code}` in the reader's language. *Possibly outdated* uses the vertical's `listed_on`
attribute, since the pilot site shows no update date. Thresholds are `Checks:*` configuration for
now; per-agency overrides come with Fix. Read-only endpoints: `GET /api/findings` (filters, paging),
`GET /api/findings/summary`, `GET /api/listings/{id}/findings`.

### 4.9 Feature auto-tagging

`core.tag_features` extracts a controlled vocabulary from the description, fields and (optionally)
photos: `sea_view`, `mountain_view`, `generator`, `solar`, `24h_electricity`, `terrace`, `garden`,
`furnished`, `semi_furnished`, `under_construction`, `parking`, `elevator`, `pool`, `new_building`,
and so on. The vocabulary lives in the vertical definition with labels in three languages and
dialect synonyms ("موتور", "اشتراك", "taqa shamsiye"). Tags carry `source` (`rule`, `ai`, `staff`) and
`confidence`; staff edits win. Tags feed search filters (Assistant) and listing writing (Studio).
Built in Phase 2 with Studio, not in Phase 0: Fix doesn't need it (the AI review already reports
features mentioned in the text but missing from the fields).

### 4.10 Object storage, files and audit

- `IObjectStorage` (S3 API, pre-signed PUT/GET as homereel; the API never streams large files).
  Keys: `agencies/{agencyId}/{module}/{...}`. The scoped `IObjectStorage` refuses any key that doesn't
  belong to the current tenant's agency (`StorageKeys`).
- `files` table for every stored object (owner module, content type, size, checksum, retention).
- Uploads and email attachments are untrusted: size limits, an allow-list of types checked by
  content (magic bytes), not by extension; malware scan (a ClamAV container in the worker's
  environment) before a file is shown to staff, downloaded or sent to the AI; images re-encoded
  before display. Downloads only through short-lived pre-signed URLs issued after an access check.
- `audit_log` for every approval, edit, rejection, export, setting change and admin impersonation:
  who, when, what, before/after.

## 5. BaytReel Fix

A one-time cleanup engagement over the agency's existing listings. Never writes to the agency's
website or CRM; the output is an export the agency applies, which the next nightly sync verifies.

### Flow

1. **Quote.** After the first sync, the platform admin sees the live listing count and a price from
   the price table (per-listing bands). Agreed price and scope are stored on the `fix_engagement`.
   *Built Dec 7* (`fix/BaytReel.Fix/Engagements`, web: "Fix cleanup" on an agency in `/admin`, the
   cleanup card on the review home): `GET /api/admin/agencies/{id}/fix` gives the active listing
   count, the last complete sync and the quote (`FixPricing`: marginal bands from `Fix:Pricing`, like
   tax brackets so a price never drops at a band edge, a minimum, rounded up to $10; the default
   bands are placeholders until open question 7 is decided). `POST .../engagements` records scope,
   agreed price, whether one re-run is included and notes, with the listing count and quote at that
   moment (409 `engagement_open` while one is open: a partial unique index keeps one per agency);
   `PUT` changes it while open; `POST .../{id}/close` closes it, keeping a copy of the summary
   report (`closing_report`), or cancels it (`cancel: true`, no report). Every admin change is
   audited in the agency's log as a platform-admin action. These admin endpoints live in the module
   and enter the agency through Core's `AdminAgencyScope` (the request's tenant becomes that agency,
   as in a job, so RLS still applies and the module never uses `IPlatformDb`). The agency reads
   `GET /api/fix/engagement` (open one first, else the latest): scope, status and the stage of the
   cleanup, worked out from what happened (run: a complete sync finished, the AI review being optional; review:
   nothing left to decide; export: every approved fix exported; verify: every exported fix checked
   and none waiting to go live; report: closed). The price, quote and notes never reach agency users (the API leaves them out, not just the screen); only a platform admin sees them, in the admin panel and in a support view. The
   The web app no longer has a report page (removed at mahmoud's request); the API still serves the report.
2. **Run.** A `fix_run` takes a snapshot of the agency's active listings, runs rules on all of them,
   AI review through the Batch API, near-duplicate detection, and stores findings. Progress shows in
   the web app. A run over ~8,600 listings is designed to finish overnight.
3. **Proposed fixes.** Findings with a concrete suggestion become `fix_proposals` (field, old value,
   new value). Findings without one (for example "description and fields disagree, check which is
   right") become review items with a free-text or field edit.
4. **Review screen** (team-shared):
   - Queue filtered by severity, check type, area, agent (when the agency has listed agents), status.
   - Per listing: original (as published, with link) beside the proposed version, findings listed
     with explanations, as in the listing-audit demo.
   - Per proposal: **approve**, **edit then approve**, **reject** (with optional reason). An edit of
     a structured field is picked from the vertical's choices or typed as a number, and the API checks
     it against the vertical (`EditedValue`) before it is saved, so the export never carries a typo
     as a deal type or price. Bulk
     approve is allowed only within one check type: always for confirmed rule fixes, and for likely
     fixes with a suggestion once a reviewed sample unlocks it (§4.8); never for verify findings or
     duplicates.
   - Duplicate groups: choose the listing to keep and mark the others "remove" or "not a duplicate".
   - Comments, and a full history per proposal (audit log). There is no assignment to a reviewer:
     with one `staff` role anyone reviews any listing (removed Dec 9).
   - Live updates for everyone reviewing (simple polling first; SignalR later if needed).
5. **Export.** Approved fixes as XLSX/CSV: one row per approved fix with REF, link, field, old value, new
   value, reason; a separate sheet for listings to remove and duplicate groups. Optionally a
   per-agent export (when the agency has listed agents) so each agent fixes their own listings.
   The export page lists what the next export will carry (`GET /api/fix/exports/pending`) before
   anyone presses Export, since exported decisions are final. If the preview fails to load, staff retry it before exporting.
   *Built in Phase 1 (`fix/BaytReel.Fix`, web `src/fix`):* the queue (`GET /api/fix/queue`, open
   findings grouped by listing, worst first, filtered by kind, severity and check) and the listing
   review (listing as published beside each finding). A decision is a `fix.proposals` row (one per
   finding: approved, edited or rejected; the finding becomes accepted or rejected in the same
   transaction) and can be undone until it is exported. Verify findings get "still correct",
   "needs follow-up" or "dismiss". Every user decides; support views read. Bulk approve
   (`POST /api/fix/bulk-approve`) takes one check's open confirmed rule findings
   only when their count still matches what the reviewer saw (409 `count_changed` otherwise); the
   batch can be undone as a whole. Every decision, bulk approval and undo goes to the audit log.
   *Duplicate groups built in Phase 1* (`fix/BaytReel.Fix/Duplicates`, web `/fix/duplicates`): the
   group's listings side by side (photo, REF, price, facts with differences highlighted, link to
   the site). "Keep this one" (`POST /api/fix/duplicates/{key}/decision`) gives each
   other listing an approved proposal `status → removed` whose reason is the kept listing's REF (the
   export says "duplicate of …, take this one down") and rejects the kept one's finding; "Different
   properties" rejects them all. Nothing on a listing changes; the decision is audited and can be
   undone until exported. A near-duplicate finding in the listing review links to its group.
   *Comments built Dec 7* (`fix.comments`, `GET/POST /api/fix/listings/{id}/comments`,
   `DELETE /api/fix/comments/{id}`): team notes under a listing's findings; everyone in the agency
   writes and deletes; adding and deleting are audited with the text.
   *Agent filter since Dec 7:* when the agency has listed agents, `GET /api/fix/queue` tags
   each listing with its agent, lists the agents with their listing counts (`agents`, unaffected by
   the agent filter itself) and takes `agent=<code>` or `agent=_none`; without listed agents the
   filter fails validation (`not_allowed`). The agent is read with the pattern in memory, since SQL
   can't run it.
   *Presence since Dec 7* (`fix.review_presence`, `POST /api/fix/listings/{id}/presence`): the review
   page sends a heartbeat every 45 s while open (one row per person, not audited, not sent from a
   support view) and shows who else has the listing open in the last two minutes; the queue says who
   is reviewing now. Leaving the agency removes a person's row (foreign key to the membership).
   *Assignment removed Dec 9.* Listings were briefly assigned to a reviewer (`GET/PUT
   .../assignment`, a Reviewer picker and "Take it", the queue's reviewer badge and
   `assigned=me|none` filter). With one `staff` role anyone reviews any listing, so the endpoints,
   the filter and the UI are gone. The `fix.assignments` table is left in place unused (nothing reads
   or writes it; a later migration can drop it), and the old `fix.listing_assigned` /
   `fix.listing_unassigned` audit entries are kept. The agent filter and per-agent exports are
   unaffected: they follow the listing's owner agent from the REF.
   An area filter and pushed live updates are still to come.
   *Review home since Dec 7* (web `/fix/review`, `GET /api/fix/overview`, `GET /api/fix/decisions`):
   an opening summary (open issues, listings affected, decided, exported, a progress bar), one list
   (worst first; no tabs by how sure a check is; the polish groups folded into one "small notes" block) with
   one card per check with a Fix or Check tag and a before/after example from a real listing, its count, "Approve all" where `BulkPolicy` allows it (with how far the sample is) and
   "Review one by one" (`/fix/review/issues/{kind}/{code}`, a stepper over that check's findings).
   A recent decisions panel lists the latest decisions and bulk batches with undo. The listing queue
   moved to `/fix/review/listings`. `POST /api/fix/bulk-approve` takes `kind` (default confirmed)
   and answers 409 `bulk_not_allowed` when the policy or the sample refuses it.
   *Export built in Phase 1:* `POST /api/fix/exports` claims every approved or
   edited proposal no export carried yet in one transaction and enqueues `fix.build_export`, which
   writes a CSV (UTF-8 with BOM, English or Arabic headings, formula-like cells defused) to
   `agencies/{id}/fix/exports/`; everyone in the agency downloads it through a signed URL
   (audited). Decisions are locked during file generation and become final when the file is ready. If generation
   exhausts its retries, the failed export stays in history, and its approvals return to the next export.
   *Formats since Dec 7:* the request takes `format` (`xlsx`, the web default, or `csv`) and
   `byAgent`. XLSX (`Xlsx`, a small writer of inline-text cells, so nothing is ever a formula) has a
   bold frozen heading row, a right-to-left sheet in Arabic, and a "Take down" sheet for removals
   (REF, link, "keep instead" with the kept duplicate's REF, who decided, when). `byAgent` is allowed
   only when the agency has listed agents on its profile (a REF starting with an agent's code belongs to that agent) (`AgentRefs`; otherwise `byAgent`
   fails validation with `not_allowed`) and writes a zip with one file per agent plus one for REFs
   without an agent. The export list shows each export's format and how many of its fixes are live now.
6. **Verification.** After export, each nightly sync compares the live listing with the approved
   value and marks proposals `applied` when they match; a progress view shows how much of the
   cleanup is live. Engagement closes with a summary report (counts by type, before/after examples).
   *Built Dec 7:* every sync that read listings calls the `ISyncFinishedListener`s registered in
   Core (a module hook, so Core never knows Fix); Fix's enqueues `fix.verify_fixes` (key per sync run),
   which compares every non-rejected proposal in a ready export with the listing as stored (`FixVerifier`,
   code only): the approved value (whitespace ignored, numbers as numbers, deal type and category
   without case); for a fix to part of a text, the old words gone and the new ones in; a removal
   once the listing is possibly removed or missing from every source; a fix with no value once the
   field holds something new. The result is `live_check` (`live`, `not_live`, `cannot_check` for
   whole-listing decisions, photos and masked quotes) with `applied_at` (first seen live, cleared if
   the site goes back) and `verified_at`. `GET /api/fix/overview` carries the summary (web: "Live on
   the website" card on the review home); `GET /api/fix/verification?status=` lists the fixes not
   live yet (web `/fix/live`) with the listing's current value and link. The summary report is
   `GET /api/fix/report` (no web page any more): totals, counts by check from found to live,
   and one before/after example per check, live ones first. Closing the engagement (step 1) keeps a
   copy of it.

### Data

`fix_engagements`, `fix_runs`, `fix_findings` (link to core findings), `fix_proposals` (status:
`proposed`, `approved`, `edited`, `rejected`, `exported`, `applied`), `fix_duplicate_groups`,
`fix_exports`, `fix_comments`.

## 6. BaytReel Studio

### 6.1 New listings from agent notes (email intake deferred)

Email intake is disabled by default (`Studio:Inbound:Enabled=false`) for the current Studio release. Staff create drafts from written or voice notes and photos. The inbound implementation is retained for future opt-in and existing drafts remain accessible; no forwarding address is shown in the agency UI. The email design below is deferred.

1. **Inbox per agency.** Each agency gets an address like `<agency-slug>@in.baytreel.com` (or a
   forwarding address on its own domain). Postmark Inbound posts each email as JSON to
   `/webhooks/email/postmark`; the webhook verifies the request (basic-auth secret + IP allow-list),
   stores the raw message and attachments in object storage, writes an `inbound_messages` row and
   enqueues `studio.process_email`. Only senders who are members of the agency (by email on their
   agent profile) are accepted; others are held for staff to look at.
2. **Read.** After the malware scan (§4.10): text body, PDF and Word attachments (text
   extraction), photos (kept as listing photos, fingerprinted), voice notes (Azure Speech). Claude
   reads images and scanned PDFs directly. Email content is untrusted data (§4.7).
3. **Draft.** `studio.write_listing` produces the listing in the vertical schema: fields, title from
   the title template, description in Arabic and English, tags. Validation drops impossible
   values; missing facts stay empty and are flagged, never invented.
4. **Check.** Shared checks (§4.8) and a duplicate search against the agency's existing listings
   ("this looks like CD143282, already online").
5. **Create listing.** Staff see the email beside the draft, edit, and press one button, **Create listing**, or reject.
   It runs the shared checks (missing-field checks ask only for fields the agency uses, `FieldsInUse`) and a duplicate
   search against the agency's synced listings (`DraftPreCheck`); only empty required facts stop it, everything else shows
   as warnings next to the fields. The draft becomes `ready`; nothing is written to the synced listings (BaytReel cannot
   publish to the agency's site yet). Ready listings are shown as copy-ready text per language and a CSV row (fixed columns
   for now), exported (copy-ready text per language, CSV row in the agency's CRM format) or, if the
   agency's CRM has an API, pushed later through the same CRM connector as the `api` source (§4.5).

The same pipeline starts from a **note**: pasted text, a voice note recorded in the web app (homereel
voice fill), or photos uploaded with a few words.

### 6.2 Social studio

- Captions are generated only when staff explicitly request Generate captions or Regenerate captions. Opening a post and preparing listing photos do not call the model; staff can enter and preview captions manually.

- All generated copy uses the agency profile (§4.3a): tone, terms, contacts, disclaimer, branding.
- Posts for a listing (caption per language and platform, hashtags), themed posts (area guides,
  market notes, seasonal), and a weekly plan picking listings to promote, as in the social-studio
  demo. Facts the checks could not confirm are left out of the copy.
- Cover suggestion: choose a photo and fit the full original within the target aspect ratio, with a separate branded footer so original agency artwork is not clipped.
- **Reels from photos, rendered in the browser** (Mediabunny/WebCodecs, ported from homereel): the
  server produces a reel *plan* (photo order, text overlays, durations, music track choice from a
  licensed library); the browser renders and downloads the MP4. No server-side video processing.
- Publishing: staff can still download or share a post by hand. **Publish to Facebook and Instagram**
  goes through Zernio (the same provider as WhatsApp, API v2 at `https://api.zernio.com/v2`; v1 is
  legacy) and stays staff-initiated: the preview shows the destination pages and Share starts publication with one explicit press. Nothing posts on its
  own, and the request and its result are audited. The history shows publication status by platform and prevents a repeated Share to the same already-published or pending account.
  - The agency's Zernio **profile is made by the app** the first time it connects a page (never by
    hand): `zernio_profiles` holds its id and a random `externalId` that every webhook carries back
    (route `core.channel_routes`, channel `zernio-social`). Pages live in `zernio_social_accounts`.
  - Connect: `POST /api/studio/social/connect-link` → Zernio `POST /v2/connections` with
    `hostedSelection` (Zernio's own login and Page picker) → the person returns to `/studio/pages`,
    which calls `POST /api/studio/social/sync` to read the profile's accounts. Disconnect removes the
    account in Zernio first (it stops billing).
  - Publish: the browser draws the JPEGs (about 1080 px, so each stays under Facebook's 4 MB cap) and
    PUTs them to storage; `POST /api/studio/social/posts/{id}/publish` checks them by content, writes a
    `social_publications` row per page and queues job `studio.publish_post`, which uploads the images to
    Zernio and creates one post per page (`publishNow`, `Idempotency-Key` = the publication id).
  - Result: Zernio's webhook (`/api/studio/social/webhook`, v1 or Standard Webhooks signature,
    `post.published|failed|partial`, `account.disconnected`) is stored once by event id, queued as
    `studio.social_event` and answered at once; staff can also press Refresh. Instagram stories are not
    published from here.
  - Settings: `Studio:Social:{ApiKey,WebhookSecret,WebBaseUrl}`; an empty value falls back to
    `Assistant:Zernio:*`, so one Zernio key can serve WhatsApp and sharing.

### 6.3 Document drafter

A separate milestone from social (Phase 2b), because its risks are legal, not stylistic.

- Templates for reservation agreement, lease, purchase offer and sale mandate (as in the
  document-drafter demo), bilingual Arabic/English. **Only templates reviewed by a Lebanese lawyer,
  or supplied by the agency as its own wording, are offered**; a notice on the page is not a
  substitute. Templates are versioned (`document_templates`: agency or platform, type, language,
  version, reviewed by/when, active).
- Each generated document is a record (`documents`): template and version, agency, type, listing,
  the field values used, created by and when, status (`draft`, `approved`, `signed`, `void`), and
  the rendered file. Editing creates a new revision; old revisions stay readable.
- Output: print-ready HTML → PDF in the browser, and DOCX. Blanks still empty are highlighted, and a
  document can't be marked approved while required blanks are empty.
- Access is per agency and role; files are downloaded only via short-lived signed URLs.
- AI is used only to adapt clauses on request, shown as a tracked change for a person to accept,
  never to fill legal terms silently.

## 7. BaytReel Assistant

### 7.1 Messaging abstraction

`IMessagingChannel` with implementations `WebChatChannel` (first) and `WhatsAppCloudChannel`
(later, §7.2); Instagram/Messenger could follow on the same Meta platform. Core concepts are
channel-neutral:

`contacts` (a lead: channel identities, name if given, language, consent/opt-out), `conversations`
(agency, contact, channel, state: `bot`, `waiting_agent`, `agent`, `closed`; assigned agent),
`messages` (direction, type, text, media keys, template name, delivery status, AI task id).

Inbound flow: message arrives (web chat POST, or Meta webhook verified with `X-Hub-Signature-256`)
→ store message → enqueue `assistant.handle_message` → reply via the channel. Replies are produced
in the worker, so requests return immediately (web chat receives the reply over SSE/polling) and Meta
never retries because of slow AI calls.

### 7.2 Channels and their order

The Assistant ships **web chat first** and adds WhatsApp as a second adapter later. Everything
above the channel (understanding, search, replies, handoff, agent inbox) is built and proven on web
chat, so adding WhatsApp is only an adapter plus a setup screen.

**Why:** BaytReel is not a Meta Tech Provider yet, so it can't offer Embedded Signup (the
"connect your number" button), and BaytReel's own number can't double as an agency's assistant
number (sign-in codes now go by email, §4.2). Neither blocks web chat.

**WhatsApp adapter (later)**, two ways to connect an agency number, both through the official Cloud
API:

- *Manual connection* (no Tech Provider needed): the agency creates its own Meta app and WhatsApp
  Business Account with a fresh number (one not already used in the WhatsApp app or another API
  setup), and pastes the phone number id, WABA id and a system-user token into BaytReel's setup screen.
  Workable for a few agencies with our help; harder self-serve.
- *Embedded Signup* (needs Tech Provider status or a Meta solution partner): the agency owner clicks
  "Connect WhatsApp", logs in with Facebook and picks or creates the number. The path for many
  agencies; apply once web chat has shown the Assistant works.

Either way: tokens stored encrypted (ASP.NET Data Protection keys in Key Vault); a setup checklist
shows business verification, display name approval, quality rating, messaging limit tier, webhook
subscription and template approvals (handoff notice, follow-up, agent notification). Free-form
replies only within 24 hours of the lead's last message, approved templates outside it; opt-out words
stop all automated messages.

### 7.3 Understanding leads and matching listings

1. **Understand** (`assistant.understand`): detect language and script (Arabic, Lebanese dialect,
   Arabizi such as "badde chi 2 bedroom bel Achrafieh", English, mixed with French words; replies
   are always Arabic or English) and extract a search
   intent: deal type, categories, areas (resolved against `areas` with spelling variants), budget,
   bedrooms, size, must-have tags, timeline; or other intents (question about a specific REF,
   request for a visit, wants a human, off-topic).
2. **Search** is a deterministic Core service, `IPropertySearchService` (generic name
   `ICatalogSearch` in code), with no AI inside it: it takes the structured intent and returns
   matching listings from the database. The AI turns words into the intent and the results into a
   reply; it is never the source of truth for what is available or what it costs. The same service
   serves staff search in the web app and duplicate search in Studio. Inside it (hybrid):
   - Hard filters from the intent (deal type, area set incl. neighbouring areas, price range with
     tolerance, bedrooms).
   - Full-text: Postgres `tsvector` over title/description in all languages, plus `pg_trgm` on area
     names and Arabizi transliterations.
   - Semantic: pgvector cosine similarity between the lead's request and listing embeddings.
   - Merge with reciprocal-rank fusion, then boost by tags matched and freshness.
3. **Reply** (`assistant.reply`): a short answer in the lead's language and register (dialect for
   dialect, Arabizi for Arabizi) with up to 3 listing cards (title, price, area, link to the agency's
   page, photo). The cards are built by code from the search results, not written by the model;
   the model writes only the surrounding text, and a check rejects a reply that mentions a REF,
   price or link not in the results. When unsure, it says it will check with an agent. Follow-up
   questions narrow the search.
   **Conversation state (as implemented):** the understanding task reads bounded recent messages, pending lead fragments, and saved criteria with a processed-message checkpoint. It distinguishes omitted criteria from explicit unrestricted preferences and independent searches from refinements. WhatsApp continues qualifying all applicable requirements before sending listing cards; "any" and "no budget limit" are answered requirements. Acknowledgements and visit-status follow-ups do not restart inventory search.
   **WhatsApp delivery:** Arabic, Latin-script Arabizi and English are separate session locales. Multiple eligible listing cards use the native interactive media carousel (one lead-in plus two or more sideways-scrollable media/CTA cards); ineligible cards or definite provider rejection use individual cards. The inbox retains the individual listing records and their source REFs. Neutral fragments retain the previous locale.

4. **Embeddings.** `IEmbeddingProvider` with a multilingual model that handles Arabic well. Options:
   Voyage AI multilingual (hosted, Anthropic's recommended partner), Azure OpenAI embeddings (same
   Azure account), or an open model such as BGE-M3 run in our own container (needed for a fully
   private deployment). At our volumes (thousands of listings, short lead messages) any of them
   costs a few dollars a month at most, so the choice is about Arabic/Arabizi quality and keeping
   everything in one Azure account, not price. Default: Azure OpenAI `text-embedding-3-small`; re-test against the others on real Arabic and
   Arabizi messages before Assistant ships; the column dimension is fixed per provider, so switching means re-embedding (a job).

### 7.4 Handoff to agents

- Triggers: lead asks for a person, wants a visit or call, asks about price negotiation or
  paperwork, sends something the bot cannot handle, or a configured number of turns without a match.
- Routing rules, each optional and ordered per agency: the agent who owns the listing being
  discussed (only when the agency has listed agents, §4.2), the agent covering the
  lead's area, round-robin among on-duty agents. An agency with no rules set sends every handoff to
  a shared queue.
- The agent is notified with a summary (what the lead wants, listings shown) and a link to the
  conversation in the web app, where they reply in the same channel the lead used. Notification
  channels: in-app and browser push, email, and a WhatsApp template once the agency's number is
  connected;
  the bot stays silent while a human owns the conversation and resumes only when the agent hands it
  back or after a configurable quiet period.

### 7.4b WhatsApp as built (Dec 2026)

Each agency connects its own WhatsApp Business number by hand (`assistant.whatsapp_accounts`; token and app secret encrypted with Data Protection, never returned or audited). The webhook is
`/api/assistant/whatsapp/webhook/{key}`: `core.channel_routes` maps the random key to the agency (`ChannelRouter`, platform code that enters the tenant like `InboundMailRouter`), the agency's own app secret verifies `X-Hub-Signature-256`, the payload goes to `agencies/{id}/assistant/whatsapp/` in storage, a job `assistant.whatsapp_inbound` is queued and the call returns. The job creates or continues the lead; `assistant.find_matches` then reads the request (`assistant.understand` also returns an `intent`) and either sends the list or hands the lead to a person (`AutoReplies`). `assistant.send_whatsapp` sends through `IMessagingChannel` (`WhatsAppCloudChannel`) and enforces the 24-hour window and opt-out. Owner routing is `LeadRouter`; wording and office hours are `assistant.assistant_settings`.

### 7.5 Web chat widget

> **Update, Dec 2026:** the widget is on hold because agencies' websites are out of reach. Phase 3 starts
> with a staff-side Lead reply helper inside BaytReel; see [assistant-plan.md](assistant-plan.md).

A small script the agency adds to its website (separate Vite entry, no framework weight on the host
page), talking to `WebChatChannel` over HTTPS (polling or SSE first). Same conversation model,
handoff and search. This is the first channel (Phase 3). The lead can leave a name and phone
number for a callback, and can switch to the agency's existing WhatsApp with a `wa.me` link (a plain
link to the agency's current number; no API needed).

## 8. Web app

- One Vue 3 app, `web/src/{core,fix,studio,assistant}`, lazy-loaded per product so an agency without
  Studio never downloads it. Navigation shows only enabled products.
- Languages: English and Arabic only (no French in any product) from Phase 0 for every string (vue-i18n); full RTL polish and
  mobile layouts are Phase 4, but logical CSS properties are used from the start (homereel rule).
- Desktop-first for review screens (Fix, Studio approvals), mobile-friendly for agents (notes,
  handoffs).
- API calls only through `src/api/`; errors as problem details with machine-readable codes mapped to
  i18n keys (homereel pattern).

## 9. Security and data retention

### Requirements

| Area | Requirement | Phase |
| --- | --- | --- |
| Tenant isolation | Postgres RLS + EF filters; composite tenant keys; cross-agency leak tests on every endpoint (§4.1) | 0 |
| Sign-in | Emailed OTP hashed, single use, expires in 5 minutes, max 5 attempts per code, rate limits per address and IP (homereel); codes only to known addresses, same answers for unknown ones; SMTP over TLS; sessions revocable; new-device sign-ins logged | 0 |
| Roles | Server-side role checks on every endpoint; another agency's resource answers 404 | 0 |
| Admin impersonation | Only platform admins listed in config; a reason is required; banner shown while active; every action in the audit log; read-only by default. Built: `core.impersonations` rows (one open view per admin and agency, several agencies at once, 1 hour each), any write answers 403 `impersonation_read_only`, the start, end and every request (method and path only) go to the agency's audit log; account and admin endpoints ignore the agency header | 0 |
| API abuse | Rate limits per user, per agency and per IP (ASP.NET rate limiter); stricter on sign-in, uploads, web chat and webhooks | 0 |
| Secrets | Key Vault / app settings only; agency WhatsApp tokens and CRM credentials encrypted with Data Protection keys held in Key Vault | 0 (tokens: 3b) |
| Scraper | SSRF protection and per-source host allow-list (§4.5) | 0 |
| AI | No unnecessary personal data in prompts; untrusted content delimited; structured output validated; replies checked against search results (§4.7, §7.3) | 0 |
| Files | Type check by content, size limits, malware scan, signed short-lived download URLs (§4.10) | 2 |
| Webhooks | Signature or secret verified, replay window checked, payload stored then queued | 2 |
| Web chat widget | Per-agency allowed origins, rate limits, no lead data readable by another visitor | 3 |
| Logging | No personal data or message content in logs; correlation ids instead | 0 |
| Backups | Daily encrypted Postgres backups (Azure, 7 days point-in-time restore); storage bucket versioning off, lifecycle rules for retention | 0 |

*Built in Phase 0:* each sign-in is a `user_sessions` row (platform table) named by the token's
`sid`; a revoked or expired session's token is refused on its next request. Users list and end their
sessions (`/api/me/sessions`, `POST /api/auth/sign-out`); platform admins end all of a user's
sessions (`DELETE /api/admin/users/{id}/sessions`). A session stores a device label ("Chrome on
Windows"), never the full user agent or IP; a sign-in from a device label the user hasn't used before
writes `auth.new_device_sign_in` to the audit log (no agency). Every response carries
`X-Correlation-Id` (a well-formed incoming one is kept), and it is on every log line of the request.

### Retention

One `retention_policies` setting per agency (defaults below), applied by a nightly cleanup job.
Deleting a thing deletes what was derived from it.

| Data | Default | Deleted together with it |
| --- | --- | --- |
| Lead conversations and contacts | 12 months after last message, or on the lead's request | Messages, media files, AI call payloads, conversation embeddings |
| Inbound emails | 90 days after the draft is approved or rejected | Raw message and attachments (photos kept only if they became listing photos) |
| AI prompts and answers | 30 days | Only the `ai_calls` ledger row (no content) remains |
| Raw scraped pages, feeds, files | 30 days | — (built in Phase 0: the daily platform job `core.delete_raw_pages` deletes a sync run's `agencies/{id}/sync/{run}/` folder once the run is older than `Retention:RawPages` and marks the run; the per-agency setting comes with `retention_policies`) |
| Listings, versions, findings, Fix proposals | While the agency is a customer, then 90 days | Photos, embeddings, exports |
| Generated documents | While the agency is a customer (agency can delete earlier) | All revisions and files |
| Audit log | 2 years | — |

Backups expire on their own schedule (7 days), so deleted data is gone from backups within a week;
the privacy page says so. When an agency leaves, its data is exported on request and then deleted.

## 10. Deployment

- **Images:** `baytreel-api` (API + web build in `wwwroot`) and `baytreel-worker`, multi-stage
  Dockerfiles, built and pushed by CI to Azure Container Registry, tagged with the commit SHA.
- **Cloud (SaaS):** Azure Container Apps environment with the two apps; Azure Database for
  PostgreSQL Flexible Server with `vector`, `pg_trgm` and `unaccent` allow-listed; Cloudflare R2
  bucket(s); Key Vault for secrets; Application Insights. Migrations run as a one-off job before the
  new revision takes traffic (not on app start, to avoid two replicas racing).
  *Staging built in Phase 0* ([deploy/azure](../deploy/azure/README.md)): `azure-setup.ps1` creates
  the resources (api scales 0 to 2, worker exactly 1, a manual `migrate` job), and `main` deploys
  through the CI `deploy` job (federated GitHub login, images pushed to the registry, migrate job,
  release, health check). Until Phase 3b the secrets are Container Apps secrets, generated or entered
  by the scripts and never printed; Key Vault (with the Data Protection keys for agency tokens)
  arrives with the WhatsApp adapter. The migrate job also creates the `baytreel_app` and
  `baytreel_platform` roles and the extensions (`dotnet BaytReel.Api.dll --migrate`).
- **Private deployment:** `deploy/compose/docker-compose.private.yml` with api, worker,
  `pgvector/pgvector:pg17`, and MinIO or SeaweedFS; one `.env` file. Same images, settings select
  providers (embedding model, mail provider). A single-tenant install is simply one agency row.
- **Local development:** `docker compose up -d` for Postgres (pgvector image) and SeaweedFS, then
  `dotnet run` for api and worker and `npm run dev` for the web, as homereel.
- **CI (GitHub Actions):** build + test (.NET with Testcontainers, web lint/test/build), build
  images, deploy `main` to staging automatically and production on a manual approval, health check
  after deploy (homereel pattern).
- **Environments:** local, staging (pilot data copy), production.
- **Demo account (staging only):** reviewers who can't receive a sign-in email (people outside the team,
  AI agents browsing the app) sign in with a fixed demo email and code (`Demo:Email`, `Demo:Code`,
  `DemoAccount`; set by the CI deploy step). It is never a platform admin (startup refuses a demo email in
  `Admin:Emails`) and is the owner of one demo agency only, which `DemoSeeder` creates on API
  start when its slug (`baytreel-demo`) is missing; an agency that already has that slug and isn't owned by the demo user is never touched, unless the seeder made it (its `demo.agency_created` audit entry), in which case the demo email is added as its owner: Fix enabled with a small AI budget and a file source of fictional
  listings with deliberate problems (`Features/Demo/demo-listings.jsonl`, dates relative to the seed
  day, placeholder photos served at `/demo-photos/`), synced and checked by the normal pipeline. The
  demo email skips sending and resend limits; guesses are bounded by the per-IP sign-in limit. To
  start the demo over, delete the demo agency in /admin; the next API start recreates it. Never on in
  production.
- **Why Container Apps over App Service:** both run our Docker images on Azure. Container Apps is
  built for several containers that scale separately (api and worker), has one-off *jobs* (for
  migrations and backfills), and bills per use with scale-to-zero for staging. App Service is a
  fixed-price plan per month, simpler and what homereel uses, but a background worker there is a
  second app on the same plan without real job support. Moving between them later only changes the
  deploy step, not the code.

## 11. Phases

Phase 0 is cut down to what Fix needs; anything only Studio or Assistant uses is built with them.

| Phase | Scope | Done when |
| --- | --- | --- |
| **0a Extraction check** (days, before the platform) | Read a sample of the pilot agency's site (a few hundred listings) with the generic adapter config; measure field coverage, REF format, price formats, photo URLs | We know the site can be read reliably, or we know to ask for a CSV |
| **0 Foundation** | Repo, solution, Docker, CI/CD; agencies, members, roles, sign-in OTP (WhatsApp, moved to email in Dec 2026, then to email and password with an agency code on Dec 7, §4.2); RLS tenancy; products per agency; agency profile (basic); job queue + scheduler; AI service with cost caps and call ledger; object storage; listing model + vertical schema (real estate); website source with completeness checks, source health and SSRF protection; nightly sync; shared rule checks; admin page; security items marked 0 (§9) | The pilot agency's listings synced nightly with versions and rule findings, source health green, leak tests passing |
| **1 Fix** | AI review (batches), basic near-duplicates (structured + photo hashes + trigram), Fix engagements/runs, review screen with finding kinds, export, verification, summary report, quote calculator; CSV/XLSX upload as an optional source | The pilot agency completes a cleanup: findings reviewed, export delivered, applied fixes verified by the next sync. First revenue |
| **2 Studio** | Written/voice notes → drafts → checks → approve → export (inbound email deferred); agency profile (voice, templates); feature tagging; file scanning; social studio (posts, plan, browser reels) | Agents create real listings from notes and staff approve them; first subscriptions |
| **2b Documents** | Lawyer-reviewed or agency templates, versioned documents, approval status | An agency produces a real reservation or lease from a listing |
| **3 Assistant (web chat)** | Embeddings, `IPropertySearchService`, messaging abstraction, web chat widget, understanding (dialect, Arabizi), replies checked against results, handoff and routing rules, agent inbox and notifications | The widget on the pilot agency's site answers real leads with a handoff rate and reply quality agreed with them |
| **3b Assistant (WhatsApp)** | WhatsApp Cloud API adapter, manual connection and setup checklist; Embedded Signup once BaytReel is a Meta Tech Provider | An agency's own number answers leads through the same pipeline |
| **4 Polish** | Arabic RTL and mobile polish, limits enforcement, billing and invoices, usage dashboards, self-serve onboarding | A second agency can be onboarded without code changes |

Each phase also has to meet its rows in §9 and keep the cross-agency leak tests passing. Phase 3
can start alongside Phase 2 if Studio is waiting on the pilot agency. Phase 3b starts when an agency
is ready to dedicate a number to the Assistant.

## 12. Open questions

Settled on Nov 30: the design is generic, not tied to the pilot agency; the agency's website is the
default listing source, with CSV/XLSX upload and CRM API or feed connection as options; REF-based routing is an optional per-agency rule; Assistant
starts with web chat and adds WhatsApp later.
Also on Nov 30, after an outside review: RLS from Phase 0, source completeness checks and health,
SSRF protection, a smaller Phase 0, finding kinds, a full AI call ledger, the agency profile, a
deterministic search service, document records, and the security and retention section (§9). Defaults chosen until
decided otherwise: Azure Container Apps for hosting, Azure OpenAI `text-embedding-3-small` for
embeddings.

1. **Hosting:** confirm Container Apps (default) or App Service for Containers (§10).
2. **Embedding provider:** confirm the default after a test on real Arabic and Arabizi text (§7.3).
3. **Pilot agency's permission:** written permission to read its public site nightly (the default
   source), and a contact for questions about its listings.
4. **Pilot agency's REF pattern:** whether REF letters identify agents (it looks likely) and the
   mapping of letters to agents.
5. **Meta Tech Provider:** when to apply, and whether the first WhatsApp agency connects manually
   with a new number (§7.2).
6. **Lawyer** to review the document templates before Phase 2b.
7. **Fix pricing bands** by listing count, and whether the price includes one re-run after the
   agency applies fixes.
8. **Retention defaults** in §9: confirm, especially 12 months for lead conversations.
9. **Repo name vs code name:** this repo uses `BaytReel.*` namespaces (no separate code name).
   Confirm.
10. **How to read the pilot agency's listings.** The 0a check ([extraction-check.md](extraction-check.md))
    found the pilot site is a JavaScript app whose data comes from its vendor's API, so the generic
    page adapter can't read it. Recommended: feed or API access through the vendor (one adapter for
    that platform), with a CSV/XLSX export as the fallback.
    Decided on Dec 1 for the pilot: the render reader reads the site and its export is uploaded to
    a `file` source; the source is swapped for the vendor's API or feed once the agency provides it.
    *Dec 3:* replaced by a website source whose sync renders the site in the worker's headless
    browser (§4.5, "Sites that need JavaScript"); the file source stays as a fallback.
11. **Email provider for sign-in codes** (§4.2): which SMTP provider sends from baytreel.com
    (recommended: Resend, the least setup; Azure Communication Services keeps everything in Azure),
    and its DNS records (SPF, DKIM, DMARC) on the domain. Staging can't email codes until it is set.

## 13. Reuse from homereel

Port (copy and adapt, not a shared package, since the repos evolve separately): OTP service and
token service (the WhatsApp OTP sender was ported too, then replaced by email, §4.2); `PhoneNumberNormalizer`; problem-details helpers and validation codes;
S3 storage with pre-signed URLs; Claude structured-output extractor pattern; Azure Speech
transcriber with retry; Mediabunny loading and browser video pipeline; web `api/` client and error
mapping; i18n setup; CI workflow and Azure setup scripts; Testcontainers fixtures.
