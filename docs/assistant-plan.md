# BaytReel Assistant: first step, the Lead reply helper

Status: proposal, Dec 12, 2026. Supersedes the website chat widget in architecture §7.5 for now.

## Why this changes

- Agencies' own websites are out of reach: we have no access to their code, so nothing is installed there.
- Agents do not use the app for now. The users are the agency's admin, HR, an office assistant or
  call-center staff. Screens and wording talk to them ("the lead", "the team"), never to agents.

So the Assistant starts **inside BaytReel** as a helper for those staff. Everything above the
channel (understanding, search, reply drafting) is the same pipeline as §7.3, so WhatsApp (3b)
and any later channel plug in without rework.

## What the staff member does

1. A lead writes to the agency (WhatsApp, phone, Instagram). Staff open **Assistant** in BaytReel.
2. They paste the lead's message, or type what the lead said on the phone, and press **Suggest reply**.
3. BaytReel shows: what the lead wants (area, budget, bedrooms, buy or rent), up to 3 matching
   listings from the agency's own catalog, and a draft reply in the lead's language (Arabic,
   Arabizi-matching Arabic, or English).
4. Staff edit the draft and copy it, then send it themselves. **Nothing is sent by BaytReel.**
5. They can note who should follow up (a free text name, not an assignment) and close the lead.

## Screens (simple, Slate & Mint, English and Arabic, RTL)

- **Assistant (list):** one list of leads: name or "Lead 12", the last thing they asked, time, status
  (New, Waiting for follow-up, Closed). One button: **New lead**.
- **Lead page:** the conversation so far (lead messages and the replies staff sent), a box to paste the
  next message, **Suggest reply**, the matching listings, and the editable draft with **Copy**.
  A line "What the lead wants" lets staff correct the understood request, then search again.
- **Empty and error states:** no matching listings (the draft says an agent will check, and invents
  nothing), AI budget reached, source listings missing.

No settings screen in this step. No routing, office hours or channels page until they are needed.

## Rules kept

- Matching listings come from the deterministic search service, never from the model. Cards are built by code.
- The draft may mention only a REF, price or link that is in the search results; a check rejects it otherwise.
- Lead messages are untrusted text: delimited in prompts, no tools for the model. Phone numbers are
  never sent to the AI; a lead is referred to by a conversation-local id.
- Copying a draft and closing a lead go to the audit log. Own-agency data only (RLS, other agency = 404).
- Not stored: anything beyond what staff paste. No contact is created from a pasted number unless staff
  type it into the lead page.

## Build order (each its own PR)

1. Module and tables (`assistant` schema: leads, messages), enable/disable per agency, empty Assistant page.
2. Lead page with manual notes (no AI): paste messages, mark status, close. Usable on its own.
3. Property search service (filters, then full text; embeddings later) and listing cards.
4. Understanding task (`assistant.understand`) and reply task (`assistant.reply`) with the reference check.
5. Later, without touching websites: WhatsApp adapter (3b), where an approved reply can be sent from BaytReel.

## Open

- Does the call center want to log phone calls (a note) as well as pasted messages? Default: yes, same box.
- Which agency data may be used in the draft (price negotiation is never answered; it says a person will follow up).
