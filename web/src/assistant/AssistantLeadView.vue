<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  addLeadMessage,
  assignLeadAgent,
  getLead,
  searchLead,
  sendWhatsApp,
  setLeadStatus,
  updateLead,
  type Lead,
  type LeadStatus,
} from '@/api/assistant'
import { getAgencyProfile, type AgentContact } from '@/api/agency'
import { errorMessageKey, applyApiError } from '@/api/errors'
import BackLink from '@/core/components/BackLink.vue'
import { formatDateTime, formatNumber, formatUsd } from '@/core/format'
import AppIcon from '@/core/components/AppIcon.vue'
import LeadMatches from './LeadMatches.vue'

/** One lead: the conversation so far, what staff add to it, who follows it up, and (for WhatsApp) the reply box. */
const emit = defineEmits<{ changed: [] }>()
const { t, locale } = useI18n()
const route = useRoute()
const id = String(route.params.id)

const lead = ref<Lead | null>(null)
const loading = ref(true)
const busy = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})

/** What the one message box does: answer the customer on WhatsApp, keep a team note, or log what the customer said. */
type ComposeMode = 'reply' | 'note' | 'said'
const mode = ref<ComposeMode>('note')
const text = ref('')
/** Staff confirm the customer agreed to WhatsApp messages; asked once, with the first message to a customer who has not written. */
const consent = ref(false)
/** The drafted reply goes into the box once, for a lead nobody has answered yet. */
let prefilled = false
/** Name and phone are edited in the header; . */
const details = ref({ name: '', phone: '' })
const editingWho = ref(false)
/** The agents listed on the agency profile, and the one staff pick for a lead whose REF named none. */
const agents = ref<AgentContact[]>([])
const pickedAgent = ref('')
/** The "Send to consultant" form of the viewing request: who, and an optional note for them. */
const sending = ref(false)
const sendNote = ref('')

/** Staff may write on WhatsApp to any open lead with a phone that has not opted out: a reply inside the 24-hour window, else the first message. */
const canWhatsApp = computed(() => {
  const l = lead.value
  return !!l && !!l.phone && l.status !== 'closed'
})
const windowOpen = computed(
  () => !!lead.value?.windowClosesAt && new Date(lead.value.windowClosesAt).getTime() > Date.now(),
)
/** The customer has not written in the last 24 hours (or ever): the message goes as the approved first-message template. */
const firstMessage = computed(() => canWhatsApp.value && !windowOpen.value)

/** When the agent was alerted, as the reader's clock shows it. */
const alertTime = computed(() =>
  lead.value?.agentAlertAt
    ? new Date(lead.value.agentAlertAt).toLocaleString(locale.value, {
        dateStyle: 'medium',
        timeStyle: 'short',
      })
    : '',
)

/** Why the Assistant is not answering on its own; the 24-hour window is judged here, from the clock. */
const stoppedCode = computed(() => {
  const l = lead.value
  if (!l || l.channel !== 'whatsapp') return null
  if (l.stoppedReason) return l.stoppedReason
  return l.windowClosesAt && !windowOpen.value ? 'window_closed' : null
})

/** A lead from a phone call gets the short page: what they want and the notes. */
const isCall = computed(() => lead.value?.channel === 'call')
const statusLabel = computed(() =>
  isCall.value && lead.value?.status !== 'closed'
    ? 'assistant.status.open'
    : `assistant.status.${lead.value?.status}`,
)

/** Staff can answer from this page only while the window is open and the lead has not opted out. */
const canReplyHere = computed(() => canWhatsApp.value && !lead.value?.optedOut)

/** The state of the agent alert is shown only once, in the side panel. */
const handOffNeeded = computed(
  () => !isCall.value && lead.value?.agentAlertStatus === 'no_agent' && agents.value.length > 0,
)

const initials = computed(() => {
  const name = lead.value?.name?.trim()
  if (!name) return ''
  return name
    .split(/\s+/)
    .slice(0, 2)
    .map((w) => Array.from(w)[0])
    .join('')
    .toUpperCase()
})

const title = computed(() =>
  lead.value
    ? (lead.value.name ??
      t('assistant.lead.numbered', { number: formatNumber(lead.value.number, locale.value) }))
    : '',
)

function show(next: Lead) {
  lead.value = next
  // The result of the search (the matches, or the no-match words) fills the box once; staff edit it and press Send.
  const first = !prefilled && next.search.state === 'done' && !!next.search.draft.text
  if (
    first &&
    canReplyHere.value &&
    !text.value &&
    !windowOpen.value &&
    !next.messages.some((m) => m.side === 'team')
  ) {
    prefilled = true
    mode.value = 'reply'
    text.value = next.search.draft.text ?? ''
  }
  details.value = {
    name: next.name ?? '',
    phone: next.phone ?? '',
  }
}

/** Runs one change; the lead on screen is replaced by what the API answers. */
async function run(action: () => Promise<Lead>, after?: () => void) {
  busy.value = true
  errorKey.value = null
  fieldErrors.value = {}
  try {
    show(await action())
    after?.()
    emit('changed')
  } catch (e) {
    applyApiError(e, fieldErrors, errorKey)
  } finally {
    busy.value = false
  }
}

/** One save for both places: the fields not on screen are sent back as they are. */
const saveDetails = (after?: () => void) =>
  run(
    () =>
      updateLead(id, {
        name: details.value.name,
        phone: details.value.phone,
        channel: lead.value?.channel ?? 'other',
        note: lead.value?.note ?? '',
      }),
    () => {
      after?.()
    },
  )
const saveWho = () => saveDetails(() => (editingWho.value = false))
const cancelWho = () => {
  if (lead.value) show(lead.value)
  fieldErrors.value = {}
  editingWho.value = false
}
/** The mode in force: a reply needs an open WhatsApp window, so anything else falls back to a note. */
const activeMode = computed<ComposeMode>(() =>
  mode.value === 'reply' && !canReplyHere.value ? 'note' : mode.value,
)
const submit = () => {
  const mine: Record<ComposeMode, () => Promise<Lead>> = {
    reply: () => sendWhatsApp(id, text.value, firstMessage.value && !lead.value?.whatsAppConsent ? consent.value : undefined),
    note: () => addLeadMessage(id, 'team', text.value),
    said: () => addLeadMessage(id, 'lead', text.value),
  }
  return run(mine[activeMode.value], () => (text.value = ''))
}
const setStatus = (status: LeadStatus) => run(() => setLeadStatus(id, status))
const assignAgent = () =>
  run(
    () => assignLeadAgent(id, pickedAgent.value),
    () => (pickedAgent.value = ''),
  )
const openSend = () => {
  if (agents.value.length === 0) {
    errorKey.value = 'assistant.lead.viewing.noConsultants'
    return
  }
  pickedAgent.value = lead.value?.ownerAgentCode ?? ''
  sendNote.value = ''
  errorKey.value = null
  fieldErrors.value = {}
  sending.value = true
}
const cancelSend = () => {
  sending.value = false
  pickedAgent.value = ''
}
const sendToConsultant = () => {
  if (!pickedAgent.value) {
    errorKey.value = 'assistant.lead.viewing.chooseFirst'
    return
  }
  return run(
    () => assignLeadAgent(id, pickedAgent.value, sendNote.value.trim()),
    () => {
      sending.value = false
      pickedAgent.value = ''
    },
  )
}
const retry = () => run(() => searchLead(id))

/** The viewing request: on every lead (also a call, or one with no REF), so staff can send it to a consultant by hand. */
const viewing = computed(() => {
  const l = lead.value
  if (!l) return null
  const status = l.agentAlertStatus
  if (isCall.value || (!status && l.handOffReason !== 'visit'))
    return { status: 'none', failed: false }
  return { status: status ?? 'pending', failed: !!status && !['sent', 'pending'].includes(status) }
})
/** The consultant a viewing summary would go to: the alerted one, else the lead's owner agent. */
const consultantName = computed(() => {
  const l = lead.value
  if (!l) return ''
  const owner = agents.value.find((a) => a.code === l.ownerAgentCode)
  return l.agentAlertName || (owner ? owner.name || owner.code : '')
})
const showSummary = ref(false)
/** The consultant the failed alert was meant for, so Retry can send it again. */
const viewingAgent = computed(() => {
  const name = lead.value?.agentAlertName
  return agents.value.find((a) => (a.name || a.code) === name)
})
const retryDelivery = () => {
  const agent = viewingAgent.value
  if (!agent) return
  pickedAgent.value = agent.code
  return assignAgent()
}
/** What the consultant receives: the same facts the alert carries, built from the lead's own data. */
const summaryLines = computed(() => {
  const l = lead.value
  if (!l) return []
  const w = l.search.wants
  const nothing = t('assistant.search.notProvided')
  const first = l.search.matches[0]
  const budget =
    w?.maxPrice != null
      ? t('assistant.search.upTo', { amount: formatUsd(w.maxPrice, locale.value, 0) })
      : nothing
  return [
    [
      t('assistant.lead.viewing.summary.lead'),
      [title.value, w?.category, w?.dealType ? t(`assistant.search.${w.dealType}`) : null]
        .filter(Boolean)
        .join(' · '),
    ],
    [t('assistant.lead.viewing.summary.budget'), budget],
    [t('assistant.lead.viewing.summary.area'), w?.area || nothing],
    ...(first
      ? [
          [
            t('assistant.lead.viewing.summary.listing'),
            [first.ref, first.title].filter(Boolean).join(' · '),
          ],
        ]
      : []),
    [t('assistant.lead.viewing.summary.consultant'), l.agentAlertName || nothing],
  ]
})

/** While BaytReel is reading the request, look again every couple of seconds. */
let poll: ReturnType<typeof setTimeout> | undefined
watch(
  lead,
  (current) => {
    clearTimeout(poll)
    if (current?.search.state !== 'searching') return
    poll = setTimeout(async () => {
      try {
        show(await getLead(id))
      } catch {
        // The next change of state or a reload shows the real error.
      }
    }, 2000)
  },
  { immediate: true },
)
onBeforeUnmount(() => clearTimeout(poll))

onMounted(async () => {
  try {
    agents.value = (await getAgencyProfile().catch(() => null))?.agents ?? []
    show(await getLead(id))
    if (canReplyHere.value && windowOpen.value) mode.value = 'reply'
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>
<template>
  <section class="chat-pane card">
    <BackLink class="back" :to="{ name: 'assistant-leads' }" :label="t('assistant.leads.title')" />
    <p v-if="errorKey" class="error-text" role="alert" data-test="lead-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="lead">
      <header class="head">
        <span class="avatar" aria-hidden="true"
          ><template v-if="initials">{{ initials }}</template
          ><AppIcon v-else name="user" small
        /></span>
        <form
          v-if="editingWho"
          class="who-block form"
          data-test="lead-who-form"
          @submit.prevent="saveWho"
        >
          <div class="field">
            <label for="d-name">{{ t('assistant.lead.name') }}</label>
            <input id="d-name" v-model="details.name" class="input" autocomplete="off" dir="auto" />
            <p v-if="fieldErrors.name" class="error-text">{{ t(fieldErrors.name) }}</p>
          </div>
          <div class="field">
            <label for="d-phone">{{ t('assistant.lead.phone') }}</label>
            <input
              id="d-phone"
              v-model="details.phone"
              class="input"
              dir="ltr"
              inputmode="tel"
              autocomplete="off"
            />
            <p v-if="fieldErrors.phone" class="error-text">{{ t(fieldErrors.phone) }}</p>
          </div>
          <div class="actions">
            <button
              type="submit"
              class="btn btn-primary"
              :disabled="busy"
              data-test="lead-who-save"
            >
              {{ t('assistant.leads.save') }}
            </button>
            <button type="button" class="btn" :disabled="busy" @click="cancelWho">
              {{ t('assistant.leads.cancel') }}
            </button>
          </div>
        </form>
        <div v-else class="who-block">
          <h2 data-test="lead-title" dir="auto">{{ title }}</h2>
          <span class="muted small">
            {{ t(`assistant.channel.${lead.channel}`)
            }}<template v-if="lead.phone">
              · <bdi dir="ltr">{{ lead.phone }}</bdi></template
            >
          </span>
        </div>
        <button
          v-if="!editingWho"
          type="button"
          class="btn"
          data-test="lead-who-edit"
          @click="editingWho = true"
        >
          {{ t('assistant.lead.edit') }}
        </button>
        <span class="badges">
          <span class="badge badge-sea" data-test="lead-status">{{ t(statusLabel) }}</span>
          <span v-if="lead.handedOff" class="badge" data-test="lead-handed-off">{{
            t('assistant.lead.handedOff')
          }}</span>
          <span v-if="lead.optedOut" class="badge badge-amber" data-test="lead-opted-out">{{
            t('assistant.lead.optedOut')
          }}</span>
        </span>
      </header>

      <div class="actions">
        <button
          v-if="lead.status === 'closed'"
          type="button"
          class="btn"
          :disabled="busy"
          :data-test="isCall ? 'lead-reopen' : 'lead-waiting'"
          @click="setStatus(isCall ? 'new' : 'waiting')"
        >
          <AppIcon name="refresh" small />{{ t('assistant.lead.reopen') }}
        </button>
        <button
          v-else-if="!isCall && lead.status !== 'waiting'"
          type="button"
          class="btn"
          :disabled="busy"
          data-test="lead-waiting"
          @click="setStatus('waiting')"
        >
          <AppIcon name="clock" small />{{ t('assistant.lead.markWaiting') }}
        </button>
        <button
          v-if="lead.status !== 'closed'"
          type="button"
          class="btn"
          :disabled="busy"
          data-test="lead-close"
          @click="setStatus('closed')"
        >
          <AppIcon name="check" small />{{ t('assistant.lead.close') }}
        </button>
      </div>

      <p v-if="lead.previousLeadId" class="note" data-test="lead-previous">
        <RouterLink :to="{ name: 'assistant-lead', params: { id: lead.previousLeadId } }">{{
          t('assistant.lead.previousLead')
        }}</RouterLink>
      </p>
      <p v-if="stoppedCode && !isCall" class="note" role="status" data-test="lead-stopped">
        {{ t(`assistant.lead.stopped.${stoppedCode}`) }}
      </p>

      <h3 v-if="isCall" class="section">{{ t('assistant.lead.timeline') }}</h3>
      <ul class="chat" data-test="lead-messages">
        <template v-for="m in lead.messages" :key="m.id">
          <li v-if="m.newSession" class="session-divider muted small" data-test="new-session">
            {{ t('assistant.lead.newSession', { date: formatDateTime(m.createdAt, locale) }) }}
          </li>
          <li class="bubble" :class="m.side">
            <span class="who muted small">
              {{ t(m.automated ? 'assistant.side.automated' : `assistant.side.${m.side}`) }} ·
              {{ formatDateTime(m.createdAt, locale) }}
              <template v-if="m.transcribed"> · {{ t('assistant.lead.voiceNote') }}</template>
            </span>
            <span v-if="m.sendError" class="error-text small" data-test="message-send-error">
              {{
                t(`assistant.lead.sendError.${m.sendError}`, t('assistant.lead.sendError.other'))
              }}
            </span>
            <span class="said" dir="auto">{{ m.text }}</span>
          </li>
        </template>
        <li v-if="!lead.messages.length" class="muted" data-test="lead-no-messages">
          {{ t('assistant.lead.noMessages') }}
        </li>
      </ul>

      <form
        v-if="lead.status !== 'closed'"
        class="reply-box form"
        data-test="lead-compose"
        @submit.prevent="submit"
      >
        <div v-if="!isCall || canReplyHere" class="chips" role="group">
          <button
            v-for="m in (canReplyHere
              ? ['reply', 'note', 'said']
              : ['note', 'said']) as ComposeMode[]"
            :key="m"
            type="button"
            class="chip"
            :class="{ on: activeMode === m }"
            :aria-pressed="activeMode === m"
            :data-test="`lead-mode-${m}`"
            @click="mode = m"
          >
            {{ t(`assistant.lead.compose.${m}`) }}
          </button>
          <InfoTip :text="t(`assistant.lead.compose.hint.${activeMode}`)" />
        </div>
        <p v-if="canWhatsApp && lead.optedOut" class="error-text" data-test="lead-wa-opted-out">
          {{ t('assistant.lead.whatsapp.optedOut') }}
        </p>
        <label
          v-else-if="activeMode === 'reply' && firstMessage && !lead.whatsAppConsent"
          class="check"
          data-test="lead-wa-consent"
        >
          <input v-model="consent" type="checkbox" />
          {{ t('assistant.lead.whatsapp.consent') }}
          <InfoTip :text="t('assistant.lead.whatsapp.firstMessage')" />
          <span v-if="fieldErrors.consent" class="error-text">{{ t(fieldErrors.consent) }}</span>
        </label>
        <InfoTip
          v-else-if="activeMode === 'reply' && firstMessage"
          :text="t('assistant.lead.whatsapp.firstMessage')"
        />
        <textarea
          v-model="text"
          class="input"
          rows="4"
          dir="auto"
          :aria-label="t('assistant.lead.messageLabel')"
          data-test="lead-text"
        />
        <p v-if="fieldErrors.text" class="error-text">{{ t(fieldErrors.text) }}</p>
        <div class="actions">
          <button
            type="submit"
            class="btn btn-primary"
            :disabled="busy || !text.trim()"
            data-test="lead-send"
          >
            {{
              t(activeMode === 'reply' ? 'assistant.lead.whatsapp.send' : 'assistant.lead.add.save')
            }}
          </button>
        </div>
      </form>
    </template>
  </section>

  <aside v-if="lead" class="side-pane">
    <section
      v-if="viewing"
      class="card viewing"
      :class="{ failed: viewing.failed }"
      data-test="lead-viewing"
    >
      <h3><AppIcon name="clock" small />{{ t('assistant.lead.viewing.title') }}</h3>
      <p v-if="viewing.status === 'none'" class="muted" data-test="viewing-empty">
        {{
          consultantName
            ? t('assistant.lead.viewing.empty', { name: consultantName })
            : t('assistant.lead.viewing.emptyNoName')
        }}
      </p>
      <template v-else>
        <dl class="rows">
          <div>
            <dt class="muted">{{ t('assistant.lead.viewing.consultant') }}</dt>
            <dd dir="auto">{{ lead.agentAlertName || t('assistant.search.notProvided') }}</dd>
          </div>
          <div v-if="alertTime">
            <dt class="muted">{{ t('assistant.lead.viewing.routed') }}</dt>
            <dd>{{ alertTime }}</dd>
          </div>
        </dl>
        <span
          class="badge"
          :class="viewing.failed ? 'badge-amber' : 'badge-sea'"
          data-test="viewing-status"
          >{{ t(`assistant.lead.viewing.${viewing.failed ? 'failed' : viewing.status}`) }}</span
        >
        <p v-if="viewing.failed" class="error-text" role="alert" data-test="viewing-failed">
          {{ t('assistant.lead.viewing.failedMessage') }}
        </p>
        <button
          v-if="viewing.failed && viewingAgent"
          type="button"
          class="btn btn-primary"
          :disabled="busy"
          data-test="viewing-retry"
          @click="retryDelivery"
        >
          <AppIcon name="refresh" small />{{ t('assistant.lead.viewing.retry') }}
        </button>
        <button
          type="button"
          class="btn"
          data-test="viewing-summary-toggle"
          @click="showSummary = !showSummary"
        >
          {{ t(showSummary ? 'assistant.lead.viewing.hide' : 'assistant.lead.viewing.view') }}
        </button>
        <dl v-if="showSummary" class="rows summary" data-test="viewing-summary">
          <div v-for="[label, value] in summaryLines" :key="label">
            <dt class="muted">{{ label }}</dt>
            <dd dir="auto">{{ value }}</dd>
          </div>
        </dl>
      </template>
      <form
        v-if="sending"
        class="form send"
        data-test="viewing-send-form"
        @submit.prevent="sendToConsultant"
      >
        <div class="field">
          <label for="v-consultant">{{ t('assistant.lead.viewing.consultant') }}</label>
          <select
            id="v-consultant"
            v-model="pickedAgent"
            class="input"
            data-test="viewing-consultant"
          >
            <option value="" disabled>{{ t('assistant.lead.viewing.choose') }}</option>
            <option v-for="a in agents" :key="a.code" :value="a.code">
              {{ a.name || a.code }}
            </option>
          </select>
          <p v-if="fieldErrors.code" class="error-text" role="alert">{{ t(fieldErrors.code) }}</p>
        </div>
        <div class="field">
          <label for="v-note">{{ t('assistant.lead.viewing.note') }}</label>
          <textarea
            id="v-note"
            v-model="sendNote"
            class="input"
            rows="2"
            maxlength="200"
            dir="auto"
            data-test="viewing-note"
          ></textarea>
          <p v-if="fieldErrors.note" class="error-text" role="alert">{{ t(fieldErrors.note) }}</p>
        </div>
        <div class="actions">
          <button type="submit" class="btn btn-primary" :disabled="busy" data-test="viewing-send">
            {{ t('assistant.lead.viewing.sendNow') }}
          </button>
          <button
            type="button"
            class="btn"
            :disabled="busy"
            data-test="viewing-send-cancel"
            @click="cancelSend"
          >
            {{ t('assistant.lead.viewing.cancel') }}
          </button>
        </div>
      </form>
      <button
        v-else
        type="button"
        class="btn btn-primary"
        data-test="viewing-open-send"
        @click="openSend"
      >
        <AppIcon name="share" small />{{
          t(
            viewing.status === 'none'
              ? 'assistant.lead.viewing.send'
              : 'assistant.lead.viewing.sendAnother',
          )
        }}
      </button>
    </section>

    <section v-if="handOffNeeded" class="card form handoff" data-test="assign-agent">
      <h3><AppIcon name="share" small />{{ t('assistant.lead.handOff') }}</h3>
      <select
        v-model="pickedAgent"
        class="input"
        :aria-label="t('assistant.lead.chooseAgent')"
        data-test="assign-select"
      >
        <option value="" disabled>{{ t('assistant.lead.chooseAgent') }}</option>
        <option v-for="a in agents" :key="a.code" :value="a.code">{{ a.name || a.code }}</option>
      </select>
      <button
        type="button"
        class="btn btn-primary"
        :disabled="busy || !pickedAgent"
        data-test="assign-btn"
        @click="assignAgent"
      >
        {{ t('assistant.lead.handOff') }}
      </button>
    </section>
    <p v-else-if="!isCall && lead.agentAlertStatus" class="note" data-test="lead-agent-alert">
      {{
        t(`assistant.lead.alert.${lead.agentAlertStatus}`, {
          name: lead.agentAlertName ?? '',
          time: alertTime,
        })
      }}
    </p>

    <LeadMatches :search="lead.search" :busy="busy" @retry="retry" />
  </aside>
</template>

<style scoped>
.chat-pane,
.side-pane {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-inline-size: 0;
}

.chat-pane {
  /* Gap and padding of the pane are its own; the cards inside the side pane carry theirs. */
  align-self: start;
}

.back {
  align-self: flex-start;
}

@media (min-width: 820px) {
  .back {
    display: none;
  }
}

.head {
  display: flex;
  align-items: center;
  gap: 12px;
  flex-wrap: wrap;
}

.who-block {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-inline-size: 0;
}

.head h2 {
  margin: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.avatar {
  display: grid;
  flex: none;
  place-items: center;
  inline-size: 44px;
  block-size: 44px;
  border-radius: 50%;
  background: var(--sea-tint);
  color: var(--sea);
  font-weight: 600;
}

.badges,
.actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.note {
  margin: 0;
  padding: 10px 12px;
  border-radius: var(--radius-sm);
  background: var(--line2);
  font-size: 14px;
}

.chat {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.session-divider {
  text-align: center;
  border-block: 1px dashed var(--line, #ccc);
  padding-block: 0.4rem;
  margin-block: 0.5rem;
  list-style: none;
}

.bubble {
  display: flex;
  flex-direction: column;
  gap: 2px;
  max-inline-size: 88%;
  padding: 10px 12px;
  border-radius: 14px;
  background: var(--line2);
}

.bubble.team {
  align-self: flex-end;
  background: var(--sea-tint);
}

.said {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.reply-box {
  padding-block-start: 14px;
  border-block-start: 1px solid var(--line);
}

.form {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.form h3,
.section {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0;
}

.handoff {
  background: var(--sea-tint);
}

.viewing {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 12px;
}

.viewing .send,
.viewing .field {
  align-self: stretch;
}

.viewing .actions {
  display: flex;
  gap: 8px;
}

.viewing h3 {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0;
}

.rows {
  display: flex;
  flex-direction: column;
  gap: 8px;
  inline-size: 100%;
  margin: 0;
}

.rows > div {
  display: flex;
  justify-content: space-between;
  gap: 12px;
}

.rows dd {
  margin: 0;
  font-weight: 600;
  text-align: end;
}

.summary {
  padding: 12px;
  border-radius: var(--radius-sm);
  background: var(--line2);
}

.small {
  font-size: 13px;
}
</style>
