# BaytReel Assistant: the full plan

Status: proposal for review, Dec 12, 2026. Docs only; nothing is built until this is agreed.
Supersedes the website chat widget in architecture §7.5 (on hold). Technical design stays in §7.

## Who uses it, and what changes

- **Users:** the agency's admin, HR, an office assistant, or call-center staff. **Not agents**, for now.
  Screens and wording speak about "the lead" and "the team", never "your listings" as an agent would.
- **Nothing is installed on the agency's website.** We have no access to it and we don't need it.
- **BaytReel never starts a conversation on its own.** It answers a lead who wrote first. On WhatsApp it sends the matching list on its own; staff take over at the visit. For calls and other chats it drafts and a person sends. A person may send the first WhatsApp message to a lead who phoned (see "First message to a lead who has not written"); the Assistant then answers once the lead replies.
- Same look as the rest of the app (Slate & Mint), English and Arabic, right-to-left, phone friendly. Simple screens, few buttons.

## The idea in one line

Two tracks run in parallel and meet in the same lead book. **Track A (staff):** a lead calls or
writes somewhere else, a staff member logs it, and BaytReel finds matching properties and drafts the
reply. **Track B (WhatsApp):** the lead chats directly with the agency's WhatsApp number and gets a list of
matching properties by itself. When the lead wants to visit, the conversation is forwarded to the person tied to that
property's REF, and staff continue from there.

## The WhatsApp flow, step by step

1. A person looking for a property messages the agency's WhatsApp number.
2. BaytReel replies in their language (Arabic, Arabizi or English), asks for what is missing (buy or rent, area, budget, bedrooms).
3. BaytReel sends a short list of matching properties from the agency's own listings (photo, price, area, REF).
4. The lead can narrow the list ("cheaper", "with parking") or ask about a specific REF.
5. When the lead says they want to visit, BaytReel stops answering, tells the lead that someone will call to arrange it, and marks the lead **Waiting for follow-up**.
6. The lead is forwarded to the person tied to that property's REF (from the agency's REF rule). If none matches, it goes to the shared queue for the call center.
7. Staff see the lead in the Assistant list with the whole chat and the properties shown, and continue the conversation in the same WhatsApp chat or by phone.
8. Callers on another number (the office line, another WhatsApp) are logged by staff as a new lead; from there the same helper finds matches and drafts the reply (Track A).

Replies about price negotiation, paperwork or anything unclear are never answered by BaytReel: it says a person will follow up and flags the lead.

## Steps, in order

Each step is its own PR and is useful on its own. **What changes with WhatsApp in parallel:** the lead
book, property search and drafting (Steps 1 to 3) are still first, because WhatsApp needs all of them.
The WhatsApp connection (now **Step 3b**) starts as soon as Step 2 works and runs next to Steps 3 and 4,
not after Step 5. Its long-lead items (number, Meta approval) should start **now**, since they take days to weeks.

**Conversations page (redesign):** the Assistant is one page with three columns: the lead list with search, the chat with the reply box, and a side panel with the customer's requirements, the matched listings, and the lead's details. **Hand off lead** shows only when no agent could be found from the REF. On a phone one column shows at a time.

### Step 1. The lead book (no AI) — built in this PR
- **For:** office assistant, call center.
- **Screens:** *Assistant* list of leads (name or "Lead 12", last thing they asked, time, status: New, Waiting for follow-up, Closed; a **New lead** button); *Lead page* with the conversation so far, a box to add what the lead said (pasted or typed from a phone call) and what we replied, a note, and Close.
- **Needs from the agency:** nothing except turning Assistant on (done by BaytReel's admin).
- **Done when:** a team can log every lead in one place instead of chat apps and paper.

### Call leads, simplified (after Step 4)
A lead logged from a phone call has a shorter flow. **Add** asks for phone, name and what they want (the channel is always *Phone call*; phone stays optional). The lead page shows, in order: what BaytReel understood with the matches and draft reply, **Next step** (owner, defaulting to whoever logged it, follow-up date with Today and Tomorrow, Close or Reopen), the notes timeline (one box, always written as the team), and the caller's name and phone. Status reads **Open** or **Closed** (stored as new, waiting or closed). WhatsApp leads keep the full page.

### Step 2. Find matching properties (no AI writing yet) — built
- **For:** call center, office assistant.
- **Screens:** on the Lead page, a small **What the lead wants** form (buy or rent, area, budget, bedrooms, type). **Find properties** shows up to 3 matches as cards (photo, price, area, link). Staff can search by hand too.
- **Needs from the agency:** their listings synced in BaytReel (already the case for Fix agencies); area names are checked against our Lebanese areas list.
- **As built (changed after review):** no search form. When staff add a lead and type or paste what the lead asked for (Arabic, Arabizi or English), BaytReel reads it with AI (`assistant.understand`, a background job: buy or rent, type, area, budget, bedrooms), searches the agency's own active listings with the deterministic `IPropertySearchService`, and shows on the Lead page what it understood plus up to 3 matches (photo, price, area, bedrooms, REF, link to the agency's page). A new message from the lead searches again; if reading fails, the lead says so and staff press **Try again**. The model only turns words into criteria; it never picks or describes listings, never sees the lead's name or number, and sends nothing. Area is matched as written words (the model writes it in English letters); spelling variants come with the Lebanese areas list.
- **Cost:** about 650 tokens in and 40 out per request. With the default model that is roughly $0.003 (a third of a cent) per request; with the small model about $0.0001. The model per task is configuration (`Ai:Tasks`), and the agency's monthly AI budget caps it.
- **Done when:** a call-center person can answer "what do you have in Achrafieh under 400k?" in seconds, from real data.

### Step 3. Draft the reply (built; understanding the message was done in Step 2)
- **For:** call center, office assistant.
- **What staff see:** under the matching properties on the Lead page, a **Draft reply** in the lead's language (Arabic script for Arabic script, Latin-script Lebanese Arabizi for Arabizi, English for English), around the listings found: REF, a few words, the price and the link. They edit it in the box, press **Copy reply** and send it themselves. **Search again** writes a fresh one. Nothing is sent by BaytReel.
- **Safety:** the draft is built from the listings found only; code then checks every REF, price and link in it, and throws the draft away (showing "couldn't write a reply this time") if one is not in the results. With no match it says the team will check and asks for what is missing. It never negotiates price or promises a visit time. The lead's name and number never go to the AI. Copying a reply goes to the audit log.
- **Cost:** a second small AI call per request, about 1,000 tokens in and 150 out: roughly $0.006 with the default model, or $0.0002 with the small one; so about $0.01 per lead in total with the default model.
- **Done when:** staff accept most drafts with small edits, measured on the pilot agency's real messages.

### Step 4. Follow-up and who owns the lead (built)
- **For:** admin, HR (to see the team's load), call center.
- **Screens:** an **Owner** (a team member, picked from a list, not an agent assignment) and a **Follow up on** date on each lead; list filters *New*, *Waiting*, *Closed* (no Mine, Due or Overdue chips).
- **Needs from the agency:** the team already has accounts. Optionally, agent names to write in "an agent will call you".
- **Done when:** no lead is forgotten and the admin can see what is open.

### Step 5. Assistant settings (built)
- **For:** admin.
- **Screens:** *Assistant setup*: name and welcome message, which areas or types to cover, and who gets which leads (by area, by listing owner from the REF, or take turns).
- **Needs from the agency:** these choices, one short conversation.

### Step 3b. WhatsApp (built; needs the agency's Meta setup before it works)
**As built:** the owner is the person who logged the lead (WhatsApp leads get one by the routing rules), picked from the team list on the Lead page together with the follow-up date. The leads page has a *Today* row (Mine, Due today, Waiting over a day) that filters the list. *Settings* (one page) holds the assistant's name, greeting and sign-off, the hand-off wording, and routing (agent code from the REF, area, take turns).
**How a WhatsApp lead flows:** Meta (set up per agency by a platform admin in Admin, never by agency staff) calls the agency's own webhook address (a random key in the URL finds the agency; the app secret signature is checked). The payload is stored, a job is queued and the call returns at once. The job makes or continues the lead and, the usual AI search runs and the list is sent back. If the lead wants a visit, asks about a person, price negotiation or anything unclear, or sends a picture or voice note, BaytReel flags the lead *Waiting* with an owner (the agent whose code is in the REF, else the shared list) and sends **no notice**; only when the lead asked directly for a visit, a person or a price talk does it send one short natural line, once (BaytReel's own wording; agencies cannot change it). The lead's page shows who follows up and why. Staff can answer from the Lead page (*Reply on WhatsApp*); that also takes the chat over. STOP / إيقاف stops every automatic message until START. **A closed lead is finished:** when the same number writes again, BaytReel starts a new lead (new number, clean search, a link back to the earlier closed lead for staff; only the opt-out carries over), and a lead that is still open but quiet for more than 24 hours forgets what it asked for before. Look-alike places are never mixed up: Dbayeh (ضبيه) and Dibbiyeh (دبيه) are decided by the Arabic spelling, and when a word could be two places the Assistant asks which one. An explicitly independent search or a switch between buy and rent starts a new search; a location refinement keeps the other answered criteria. BaytReel never starts a conversation, and free-form messages go out only within 24 hours of the lead's last message.
**Conversation context:** the understanding task receives the latest message, up to 16 recent messages within the active session (bounded excerpts), pending user fragments, previous language and saved criteria. A checkpoint in the existing wants JSON records which message was processed; search workers serialize by lead, and superseded jobs leave their fragments for the latest job. Qualification is still required before showing results: deal type, property type (or inferred home), area, bedrooms when applicable and budget. Each requirement may be a specific value or explicitly unrestricted; an omitted field stays unknown, and deliberately unrestricted fields are not asked again. An explicit new search resets the previous criteria, while refinements keep unchanged answers. Thanks, follow-up about a pending visit and requests for more listings are distinct intents. The model configuration and deterministic inventory search are unchanged.

**WhatsApp presentation:** the understanding task distinguishes Arabic, Arabizi and English; neutral numbers and acknowledgements keep the session locale. All automatic qualification questions, notices, card titles, card labels and lead-ins use that locale; property references, source place names, URLs and original descriptions remain source data. Arabic cards separate facts and use bidirectional isolates for numbers and identifiers. When two or more matches have photos and links and their compact bodies fit the provider limit, the lead-in and matching cards are sent in one native horizontal media carousel (Meta or Zernio), within the existing 24-hour window. A definite provider rejection or ineligible card falls back to the original individual messages. Staff still see each listing record in the inbox; the lead-in stores the provider message ID, and the children store unique local delivery markers (`carousel:{headId}:{index}`), not provider IDs. A transient error retries the carousel rather than sending duplicate individual cards. No database migration or AI-model change is required.


**Not built yet:** approved message templates for outside the 24-hour window, one-click Meta connection (Embedded Signup), delivery and read receipts, notifying the owner by email or WhatsApp (the Today row is the only reminder).

**Original plan:**
- **For:** admin to connect once; call center to use.
- **What changes:** the agency's own WhatsApp Business number is connected to BaytReel. Incoming messages appear in the lead list by themselves, and BaytReel answers the lead on its own from the same number (understanding the request and sending the matching list), inside WhatsApp's 24-hour rule (approved message templates outside it). Opt-out words stop all automatic messages.
- **Needs from the agency:** a **new number** not already used in the WhatsApp app, a Meta business account (we help), business verification and message templates approved by Meta. Setup checklist screen shows each item. Manual connection first; one-click connection once BaytReel is a Meta partner.
- **Forwarding:** at "I want to visit", the lead goes to the person tied to the property's REF, else the shared queue (this is the routing rule from Step 5, so a simple version of it, REF first, is built here).
- **Done when:** a real lead on the agency's number gets a matching list, and a visit request reaches the right person, without copy and paste.

### Optional later
- Other channels through the same pipeline (Instagram or Messenger messages) if the agency wants them.
- A shareable "contact us" link the agency can put in ads or social bios, only if they ask; it needs nothing on their site.
- Letting BaytReel also handle more of the chat on its own, such as answering questions about a specific property. For now, only the matching list is automatic.

## Rules we keep through every step
- **On WhatsApp, BaytReel answers on its own up to the matching list** (it only states facts from the agency's listings). **Staff step in at the end:** when the lead wants a visit, or asks about price negotiation, paperwork or anything unclear, BaytReel stops, says a person will follow up, and flags the lead. In Track A (calls and other chats), a person still reads and sends every reply.
- Property facts come from the agency's listings, never invented; prices and agreed deals are not discussed.
- Lead messages are treated as untrusted text. Phone numbers are never sent to the AI.
- Each agency sees only its own leads (another agency's lead answers "not found"). Copying a reply and closing a lead are recorded in the audit log.
- No money amounts from BaytReel's own pricing appear on agency screens.

## WhatsApp: what the agency must provide
- A **new number** for the Assistant (not already in the WhatsApp app or another API setup). The office's current WhatsApp can't be used as it is.
- A Meta business account and business verification (we guide them; can take days to weeks).
- Display name approval and message templates approved by Meta (handoff notice, follow-up).
- Someone who owns it: the admin connects the number once and keeps the checklist green.

## Risks
- **Meta approval and number delays.** Mitigation: start now; Track A works meanwhile.
- **Wrong or invented answers going straight to a lead.** Mitigation: property facts only from the listings, a check on every reply, no price talk.
- **Lead messages trying to trick the AI.** Mitigation: messages are treated as untrusted text; the AI can't change data or send anything by itself.
- **WhatsApp rules:** free replies only within 24 hours of the lead's last message, templates after that; "stop" must stop all automatic messages.
- **Out-of-date listings** (sold or removed) shown to leads. Mitigation: only listings currently active; Fix keeps the data clean.
- **Wrong forwarding** when the REF doesn't identify an owner: falls back to the shared queue, never silently drops the lead.
- **Cost:** each AI reply and WhatsApp conversation costs money; the agency's AI budget caps it.
- **Privacy:** phone numbers stay with staff and WhatsApp, and are never sent to the AI.

## What we still need to decide (open)
0. **Decided, to confirm:** the WhatsApp assistant sends the matching list on its own, and staff contribute at the end, at the visit. We read "staff will contribute in the end" this way. Another reading: staff should also read the chat after the fact and can step in anytime (proposed: yes, they can always open any chat and take over). If you meant staff should approve before anything is sent, say so and we switch back to approval for every message.
1. Should phone-call notes and pasted chat messages live in the same box? (Proposed: yes.)
2. For Step 4, is "Owner" a team member, or just free text (a name)? (Proposed: team member.)
3. Which pilot agency's real lead messages (anonymised) can we use to test Step 3?
4. Does any agency already have a spare WhatsApp number it can dedicate (Step 3b)?

## Technical notes (short)
New `assistant` module and schema per the architecture; leads and messages tables with the agency's row security; search is a normal database search (words, filters and later meaning-based matching), not the AI; AI tasks `assistant.understand` and `assistant.reply` with a check on the result. Details in architecture §7.

## WhatsApp through Zernio

WhatsApp now goes through [Zernio](https://zernio.com), which holds the Meta connection (coexistence: the agency's number keeps working in the WhatsApp Business app). The direct Meta Cloud API path stays as a fallback for an agency that has no Zernio account; an agency with one uses Zernio only (`ProviderChannel`). Everything above the channel (leads, search, replies, alerts, templates) is unchanged.

- **One webhook for all agencies:** `POST /api/assistant/zernio/webhook`. The call is signed (`X-Zernio-Signature`, hex HMAC-SHA256 of the body, or the v2 `webhook-signature`) with one platform secret (`Assistant:Zernio:WebhookSecret`). It is checked before anything is read; the payload is then filed, a job `assistant.zernio_inbound` queued and the call answered at once. The agency is found by the Zernio account id in the payload (`account.accountId`), stored as the key of the agency's `zernio` row in `core.channel_routes`. Only `message.received` is used; messages the business sent (an echo, or a reply typed in the WhatsApp Business app), other platforms, and senders without a phone number are ignored. A voice note is fetched from its attachment address with the API key (only from Zernio's own host).
- **Sending:** `POST {Assistant:Zernio:ApiBaseUrl}/messages` with `accountId`, `to` and `message` / `interactive` (card) / `template` / `attachmentUrl` (image), `Authorization: Bearer <API key>` and an `Idempotency-Key`. 429 and 5xx are retried by the job; other 4xx are not.
- **Server configuration** (environment variables, set with `deploy/azure/azure-secrets.ps1`, never in code, the database or chat): `Assistant__Zernio__ApiKey`, `Assistant__Zernio__WebhookSecret`, `Assistant__Zernio__ProfileId`, `Assistant__Zernio__WebBaseUrl`, and `Assistant__WhatsApp__PublicBaseUrl` for the address shown in Admin. Once, register the webhook at Zernio with that address, the same secret and the `message.received` event.
- **The agency connects itself (Assistant settings > Connect WhatsApp):** the button asks the API for Zernio's connect page (`onboarding=business_app`, coexistence); the agency scans the code and enters its own number there. The return address carries a sealed, one-hour token naming the agency, so only a connection that agency started can be saved for it; the web app posts the returned account id and number to `POST /api/assistant/zernio/connect`. The page then shows the number, and **Disconnect WhatsApp** removes it (`DELETE /api/assistant/zernio`). Staff never see or type the account id. An account already used by another agency is refused.
- **Per agency, by an admin as a fallback (Admin > the agency > WhatsApp):** the Zernio account id and number, saved by hand, or through **Connect with WhatsApp**, which sends the admin to Zernio's connect page (`onboarding=business_app`) and saves the account id Zernio returns. The panel shows what the server has (API key, secret), the webhook address, the last call and the first message received. Templates `lead_first_message` and `agent_lead_alert` must be approved under the WhatsApp Business account Zernio uses.

## Agent alerts on WhatsApp

Agents never sign in. In the agency profile (Agents tab) the agency lists each agent's REF code and WhatsApp phone.
When a lead needs a person (a visit, a person, a price talk, anything unclear, or a failed search), job `assistant.agent_alert` sends the
agent on the lead's REF an approved WhatsApp **template** (agents are outside the 24-hour window): the lead's name or number, a
the matched property, its REF, the request in a few plain words (built from the understood request, never the lead's own text) and the lead's number for a `wa.me` link. No agent on the REF means the lead shows as unassigned in the leads list; staff pick an agent on the lead (`POST /api/assistant/leads/{id}/agent`) and that agent gets the same alert. Sent once per lead. An agent who
sends STOP from their number is not alerted until START, and a message from an agent or office number never becomes a lead. The lead
page shows who was alerted and when, or why nobody was (`no_agent`, `agent_opted_out`, `not_connected`, `failed`). This records the
send, not delivery: delivery receipts are not read yet.

Template `agent_lead_alert` (language `en`, category Utility), body:
`New inquiry received:\nClient: {{1}}\nProperty: {{2}} (Ref: {{3}})\nRequest: {{4}}\nWhatsApp: https://wa.me/{{5}}\nPlease contact them as soon as possible.`
Variables in order: client (name or "Lead N"), property (the matched listing in plain words, e.g. "Apartment for sale in Achrafieh, 2 bedrooms"; what the lead asked for when none matched), REF, request (why a person is needed, e.g. "Wants to arrange a visit", plus the optional note, one line), the lead's phone as digits only with country code (`-` when none).

The WhatsApp connection (phone number ID, business account ID, access token and app secret, stored encrypted, with the callback address, verify token and a checklist) is set up per agency by a platform admin in Admin.

**No reply-language, automatic-list or office-hours setting:** replies are always in the lead's language and the matching list is always sent on its own (these settings and the handoff wording were removed, and one handoff text is always used; their columns stay until a migration drops them).

## First message to a lead who has not written

A lead logged from a call has a phone number but has never written to the agency's WhatsApp, so WhatsApp allows only an approved
template. On the lead page the existing message box is filled with the search result (the matches, or the "the team will check" words
when nothing fits). Staff edit it, tick that the customer agreed to be messaged on WhatsApp (recorded once: who and when, audited as
`assistant.whatsapp_first_message_sent`) and press Send. The worker sends template `lead_first_message` (`Assistant:WhatsApp:FirstMessageTemplate`),
in `ar` when the text is Arabic and `en` otherwise; the lead becomes a WhatsApp lead, is not handed off, and when they reply the
normal Assistant flow answers (listing cards, hand-off, STOP/START). Text staff logged as "Customer said" never opens the 24-hour window;
only a message that really arrived on WhatsApp does. Inside the window the text goes as a normal message and the chat is handed to the team, as before.

What staff can edit: the middle text only (one line, up to 600 characters, line breaks are removed). The greeting with the lead's first name,
the agency name and the closing lines are fixed in the template.

Template `lead_first_message`, category Marketing, submit in English and Arabic:
- `en`: `Hello {{1}}, this is {{2}}. {{3}} Reply to this message and our assistant will help you further. Reply STOP to stop messages.`
- `ar`: `مرحبًا {{1}}، معك {{2}}. {{3}} ردّ على هذه الرسالة وسيساعدك مساعدنا. للتوقف ردّ بكلمة إيقاف.`

Variables: {{1}} the lead's first name (or "there" / "عزيزي العميل"), {{2}} the agency name, {{3}} the editable text.
