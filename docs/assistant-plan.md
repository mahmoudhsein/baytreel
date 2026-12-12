# BaytReel Assistant: the full plan

Status: proposal for review, Dec 12, 2026. Docs only; nothing is built until this is agreed.
Supersedes the website chat widget in architecture §7.5 (on hold). Technical design stays in §7.

## Who uses it, and what changes

- **Users:** the agency's admin, HR, an office assistant, or call-center staff. **Not agents**, for now.
  Screens and wording speak about "the lead" and "the team", never "your listings" as an agent would.
- **Nothing is installed on the agency's website.** We have no access to it and we don't need it.
- **BaytReel never contacts a lead on its own.** It suggests; a person reads, edits and sends.
- Same look as the rest of the app (Slate & Mint), English and Arabic, right-to-left, phone friendly. Simple screens, few buttons.

## The idea in one line

A lead writes to the agency. A staff member pastes it into BaytReel. BaytReel finds the matching
properties from the agency's own listings and drafts a reply in the lead's language. Staff send it themselves.
Later, the same thing happens inside the agency's WhatsApp number.

## Steps, in order

Each step is its own PR and is useful on its own.

### Step 1. The lead book (no AI)
- **For:** office assistant, call center.
- **Screens:** *Assistant* list of leads (name or "Lead 12", last thing they asked, time, status: New, Waiting for follow-up, Closed; a **New lead** button); *Lead page* with the conversation so far, a box to add what the lead said (pasted or typed from a phone call) and what we replied, a note, and Close.
- **Needs from the agency:** nothing except turning Assistant on (done by BaytReel's admin).
- **Done when:** a team can log every lead in one place instead of chat apps and paper.

### Step 2. Find matching properties (no AI writing yet)
- **For:** call center, office assistant.
- **Screens:** on the Lead page, a small **What the lead wants** form (buy or rent, area, budget, bedrooms, type). **Find properties** shows up to 3 matches as cards (photo, price, area, link). Staff can search by hand too.
- **Needs from the agency:** their listings synced in BaytReel (already the case for Fix agencies); area names are checked against our Lebanese areas list.
- **Done when:** a call-center person can answer "what do you have in Achrafieh under 400k?" in seconds, from real data.

### Step 3. Understand the message and draft the reply
- **For:** call center, office assistant.
- **Screens:** **Suggest reply** on the Lead page. BaytReel fills **What the lead wants** from the pasted message (Arabic, Lebanese dialect, Arabizi, English), shows the matches, and writes a short draft reply in the lead's language with the property links. Staff edit and **Copy**.
- **Needs from the agency:** nothing new. Optional: a greeting and sign-off line, and the agency name to use.
- **Safety:** the draft can mention only properties, prices and links that were found; if unsure it says someone will check. Price negotiation and paperwork are never answered; the draft says a person will follow up.
- **Done when:** staff accept most drafts with small edits, measured on the pilot agency's real messages.

### Step 4. Follow-up and who owns the lead
- **For:** admin, HR (to see the team's load), call center.
- **Screens:** an **Owner** (a team member, picked from a list, not an agent assignment) and a **Follow up on** date on each lead; list filters *Mine*, *Waiting*, *Closed*; a short *Today* box on the Assistant page ("3 leads waiting more than a day").
- **Needs from the agency:** the team already has accounts. Optionally, agent names to write in "an agent will call you".
- **Done when:** no lead is forgotten and the admin can see what is open.

### Step 5. Assistant settings (only when asked for)
- **For:** admin.
- **Screens:** *Assistant setup*: greeting and sign-off, reply language default, office hours and out-of-hours line, which areas or types to cover, and who gets which leads (by area, by listing owner from the REF, or take turns).
- **Needs from the agency:** these choices, one short conversation.

### Step 6. WhatsApp (needs no website change)
- **For:** admin to connect once; call center to use.
- **What changes:** the agency's own WhatsApp Business number is connected to BaytReel. Incoming messages appear in the lead list by themselves; staff approve the drafted reply and BaytReel sends it from the same number, inside WhatsApp's 24-hour rule (approved message templates outside it). Opt-out words stop all automatic messages.
- **Needs from the agency:** a **new number** not already used in the WhatsApp app, a Meta business account (we help), business verification and message templates approved by Meta. Setup checklist screen shows each item. Manual connection first; one-click connection once BaytReel is a Meta partner.
- **Done when:** a real lead on the agency's number gets a reviewed reply without copying and pasting.

### Optional later
- Other channels through the same pipeline (Instagram or Messenger messages) if the agency wants them.
- A shareable "contact us" link the agency can put in ads or social bios, only if they ask; it needs nothing on their site.
- Letting a trusted team automatically send replies to simple questions. Off by default; a decision for each agency.

## Rules we keep through every step
- Nothing goes to a lead without a person pressing send (until Step 6, and then only after approval).
- Property facts come from the agency's listings, never invented; prices and agreed deals are not discussed.
- Lead messages are treated as untrusted text. Phone numbers are never sent to the AI.
- Each agency sees only its own leads (another agency's lead answers "not found"). Copying a reply and closing a lead are recorded in the audit log.
- No money amounts from BaytReel's own pricing appear on agency screens.

## What we still need to decide (open)
1. Should phone-call notes and pasted chat messages live in the same box? (Proposed: yes.)
2. For Step 4, is "Owner" a team member, or just free text (a name)? (Proposed: team member.)
3. Which pilot agency's real lead messages (anonymised) can we use to test Step 3?
4. Does any agency already have a WhatsApp number it can dedicate (Step 6)?

## Technical notes (short)
New `assistant` module and schema per the architecture; leads and messages tables with the agency's row security; search is a normal database search (words, filters and later meaning-based matching), not the AI; AI tasks `assistant.understand` and `assistant.reply` with a check on the result. Details in architecture §7.
