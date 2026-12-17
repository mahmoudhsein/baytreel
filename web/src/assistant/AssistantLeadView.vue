<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  addLeadMessage,
  assignLeadAgent,
  getLead,
  getTeam,
  searchLead,
  sendWhatsApp,
  setLeadStatus,
  updateLead,
  type Lead,
  type LeadChannel,
  type LeadStatus,
  type MessageSide,
  type TeamMember,
} from '@/api/assistant'
import { getAgencyProfile, type AgentContact } from '@/api/agency'
import { errorMessageKey, applyApiError } from '@/api/errors'
import BackLink from '@/core/components/BackLink.vue'
import { formatDateTime, formatNumber } from '@/core/format'
import LeadMatches from './LeadMatches.vue'

/** One lead: the conversation so far, what staff add to it, who follows it up, and (for WhatsApp) the reply box. */
const { t, locale } = useI18n()
const route = useRoute()
const id = String(route.params.id)

const lead = ref<Lead | null>(null)
const loading = ref(true)
const busy = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const saved = ref(false)

const side = ref<MessageSide>('lead')
const text = ref('')
const details = ref({
  name: '',
  phone: '',
  channel: 'other' as LeadChannel,
  note: '',
  ownerUserId: '',
  followUpOn: '',
})
const team = ref<TeamMember[]>([])
const waText = ref('')
/** The agents listed on the agency profile, and the one staff pick for a lead whose REF named none. */
const agents = ref<AgentContact[]>([])
const pickedAgent = ref('')

/** Staff may answer on WhatsApp only while the 24-hour window is open and the lead has not opted out. */
const canWhatsApp = computed(() => {
  const l = lead.value
  return !!l && l.channel === 'whatsapp' && !!l.phone && l.status !== 'closed' && !!l.windowClosesAt
})
const windowOpen = computed(
  () => !!lead.value?.windowClosesAt && new Date(lead.value.windowClosesAt).getTime() > Date.now(),
)

/** When the agent was alerted, as the reader's clock shows it. */
const alertTime = computed(() =>
  lead.value?.agentAlertAt
    ? new Date(lead.value.agentAlertAt).toLocaleString(locale.value, { dateStyle: 'medium', timeStyle: 'short' })
    : '',
)

/** Why the Assistant is not answering on its own; the 24-hour window is judged here, from the clock. */
const stoppedCode = computed(() => {
  const l = lead.value
  if (!l || l.channel !== 'whatsapp') return null
  if (l.stoppedReason) return l.stoppedReason
  return l.windowClosesAt && !windowOpen.value ? 'window_closed' : null
})

/** A lead from a phone call gets the short page: what they want, the next step, the notes. */
const isCall = computed(() => lead.value?.channel === 'call')
const statusLabel = computed(() =>
  isCall.value && lead.value?.status !== 'closed' ? 'assistant.status.open' : `assistant.status.${lead.value?.status}`,
)

function followUpIn(days: number) {
  const d = new Date()
  d.setDate(d.getDate() + days)
  details.value.followUpOn = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

const title = computed(() =>
  lead.value
    ? (lead.value.name ?? t('assistant.lead.numbered', { number: formatNumber(lead.value.number, locale.value) }))
    : '',
)

function show(next: Lead) {
  lead.value = next
  details.value = {
    name: next.name ?? '',
    phone: next.phone ?? '',
    channel: next.channel,
    note: next.note ?? '',
    ownerUserId: next.ownerUserId ?? '',
    followUpOn: next.followUpOn ?? '',
  }
}

/** Runs one change; the lead on screen is replaced by what the API answers. */
async function run(action: () => Promise<Lead>, after?: () => void) {
  busy.value = true
  errorKey.value = null
  fieldErrors.value = {}
  saved.value = false
  try {
    show(await action())
    after?.()
  } catch (e) {
    applyApiError(e, fieldErrors, errorKey)
  } finally {
    busy.value = false
  }
}

const send = () =>
  run(() => addLeadMessage(id, isCall.value ? 'team' : side.value, text.value), () => (text.value = ''))
const saveDetails = () =>
  run(
    () =>
      updateLead(id, {
        ...details.value,
        ownerUserId: details.value.ownerUserId || null,
        followUpOn: details.value.followUpOn || null,
      }),
    () => (saved.value = true),
  )
const sendOnWhatsApp = () => run(() => sendWhatsApp(id, waText.value), () => (waText.value = ''))
const setStatus = (status: LeadStatus) => run(() => setLeadStatus(id, status))
const assignAgent = () => run(() => assignLeadAgent(id, pickedAgent.value), () => (pickedAgent.value = ''))
const retry = () => run(() => searchLead(id))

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
    team.value = await getTeam().catch(() => [])
    agents.value = (await getAgencyProfile().catch(() => null))?.agents ?? []
    show(await getLead(id))
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="lead">
    <BackLink :to="{ name: 'assistant-leads' }" :label="t('assistant.leads.title')" />
    <p v-if="errorKey" class="error-text" role="alert" data-test="lead-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="lead">
      <div class="head">
        <h2 data-test="lead-title">{{ title }}</h2>
        <span class="badge" data-test="lead-status">{{ t(statusLabel) }}</span>
        <span v-if="lead.handedOff" class="badge" data-test="lead-handed-off">{{ t('assistant.lead.handedOff') }}</span>
        <span v-if="lead.optedOut" class="badge warn" data-test="lead-opted-out">{{ t('assistant.lead.optedOut') }}</span>
      </div>
      <p v-if="lead.previousLeadId" class="muted" data-test="lead-previous">
        <RouterLink :to="{ name: 'assistant-lead', params: { id: lead.previousLeadId } }">{{ t('assistant.lead.previousLead') }}</RouterLink>
      </p>
      <p v-if="stoppedCode && !isCall" class="muted" data-test="lead-stopped">{{ t(`assistant.lead.stopped.${stoppedCode}`) }}</p>
      <p v-if="lead.agentAlertStatus && !isCall" class="muted" data-test="lead-agent-alert">
        {{ t(`assistant.lead.alert.${lead.agentAlertStatus}`, { name: lead.agentAlertName ?? '', time: alertTime }) }}
      </p>
      <div v-if="!isCall && lead.agentAlertStatus === 'no_agent' && agents.length" class="row" data-test="assign-agent">
        <select v-model="pickedAgent" class="input" :aria-label="t('assistant.lead.chooseAgent')" data-test="assign-select">
          <option value="" disabled>{{ t('assistant.lead.chooseAgent') }}</option>
          <option v-for="a in agents" :key="a.code" :value="a.code">{{ a.name || a.code }}</option>
        </select>
        <button type="button" class="btn btn-primary" :disabled="busy || !pickedAgent" data-test="assign-btn" @click="assignAgent">
          {{ t('assistant.lead.assign') }}
        </button>
      </div>
      <div v-if="!isCall" class="actions">
        <button v-if="lead.status !== 'waiting'" type="button" class="btn" :disabled="busy" data-test="lead-waiting" @click="setStatus('waiting')">
          {{ t(lead.status === 'closed' ? 'assistant.lead.reopen' : 'assistant.lead.markWaiting') }}
        </button>
        <button v-if="lead.status !== 'closed'" type="button" class="btn" :disabled="busy" data-test="lead-close" @click="setStatus('closed')">
          {{ t('assistant.lead.close') }}
        </button>
      </div>

      <LeadMatches v-if="isCall" :lead-id="lead.id" :search="lead.search" :busy="busy" @retry="retry" />
      <form v-if="isCall" class="card form next-step" data-test="lead-next-step" @submit.prevent="saveDetails">
        <h3>{{ t('assistant.lead.nextStep') }}</h3>
        <div class="field">
          <label for="n-owner">{{ t('assistant.lead.owner') }}</label>
          <select id="n-owner" v-model="details.ownerUserId" class="input" data-test="lead-owner">
            <option value="">{{ t('assistant.lead.noOwner') }}</option>
            <option v-for="m in team" :key="m.userId" :value="m.userId">{{ m.name }}</option>
          </select>
          <p v-if="fieldErrors.ownerUserId" class="error-text">{{ t(fieldErrors.ownerUserId) }}</p>
        </div>
        <div class="field">
          <label for="n-follow">{{ t('assistant.lead.followUp') }}</label>
          <input id="n-follow" v-model="details.followUpOn" type="date" class="input" dir="ltr" data-test="lead-follow-up" />
          <div class="actions">
            <button type="button" class="btn" data-test="follow-today" @click="followUpIn(0)">{{ t('assistant.lead.today') }}</button>
            <button type="button" class="btn" data-test="follow-tomorrow" @click="followUpIn(1)">{{ t('assistant.lead.tomorrow') }}</button>
          </div>
        </div>
        <div class="actions">
          <button type="submit" class="btn btn-primary" :disabled="busy" data-test="lead-details-save">{{ t('assistant.lead.saveDetails') }}</button>
          <button v-if="lead.status !== 'closed'" type="button" class="btn" :disabled="busy" data-test="lead-close" @click="setStatus('closed')">{{ t('assistant.lead.close') }}</button>
          <button v-else type="button" class="btn" :disabled="busy" data-test="lead-reopen" @click="setStatus('new')">{{ t('assistant.lead.reopen') }}</button>
        </div>
        <p v-if="saved" class="muted" role="status">{{ t('assistant.lead.saved') }}</p>
      </form>

      <h3 v-if="isCall" class="section">{{ t('assistant.lead.timeline') }}</h3>
      <ul class="chat" data-test="lead-messages">
        <template v-for="m in lead.messages" :key="m.id">
        <li v-if="m.newSession" class="session-divider muted small" data-test="new-session">
          {{ t('assistant.lead.newSession', { date: formatDateTime(m.createdAt, locale) }) }}
        </li>
        <li class="bubble" :class="m.side">
          <span class="who muted small">
            {{ t(m.automated ? 'assistant.side.automated' : `assistant.side.${m.side}`) }} · {{ formatDateTime(m.createdAt, locale) }}
            <template v-if="m.transcribed"> · {{ t('assistant.lead.voiceNote') }}</template>
          </span>
          <span v-if="m.sendError" class="error-text small" data-test="message-send-error">
            {{ t(`assistant.lead.sendError.${m.sendError}`, t('assistant.lead.sendError.other')) }}
          </span>
          <span class="said" dir="auto">{{ m.text }}</span>
        </li>
        </template>
        <li v-if="!lead.messages.length" class="muted" data-test="lead-no-messages">{{ t('assistant.lead.noMessages') }}</li>
      </ul>

      <form v-if="lead.status !== 'closed'" class="card form timeline-add" data-test="lead-add" @submit.prevent="send">
        <div v-if="!isCall" class="chips" role="group">
          <button
            v-for="s in ['lead', 'team']"
            :key="s"
            type="button"
            class="chip"
            :class="{ on: side === s }"
            :aria-pressed="side === s"
            :data-test="`lead-side-${s}`"
            @click="side = s as MessageSide"
          >
            {{ t(`assistant.lead.add.${s}`) }}
          </button>
        </div>
        <textarea v-model="text" class="input" rows="4" dir="auto" :aria-label="t('assistant.lead.messageLabel')" data-test="lead-text" />
        <p v-if="fieldErrors.text" class="error-text">{{ t(fieldErrors.text) }}</p>
        <button type="submit" class="btn btn-primary" :disabled="busy || !text.trim()" data-test="lead-send">
          {{ t('assistant.lead.add.save') }}
        </button>
      </form>

      <form v-if="canWhatsApp" class="card form" data-test="lead-whatsapp" @submit.prevent="sendOnWhatsApp">
        <h3>{{ t('assistant.lead.whatsapp.title') }} <InfoTip :text="t('assistant.lead.whatsapp.hint')" /></h3>
        <p v-if="lead.optedOut" class="error-text" data-test="lead-wa-opted-out">{{ t('assistant.lead.whatsapp.optedOut') }}</p>
        <p v-else-if="!windowOpen" class="error-text" data-test="lead-wa-closed">{{ t('assistant.lead.whatsapp.closed') }}</p>
        <template v-else>
          <textarea v-model="waText" class="input" rows="4" dir="auto" :aria-label="t('assistant.lead.messageLabel')" data-test="lead-wa-text" />
          <p v-if="fieldErrors.text" class="error-text">{{ t(fieldErrors.text) }}</p>
          <div class="actions">
            <button type="submit" class="btn btn-primary" :disabled="busy || !waText.trim()" data-test="lead-wa-send">
              {{ t('assistant.lead.whatsapp.send') }}
            </button>
            <button v-if="lead.search.draft.text" type="button" class="btn" data-test="lead-wa-use-draft" @click="waText = lead.search.draft.text ?? ''">
              {{ t('assistant.lead.whatsapp.useDraft') }}
            </button>
          </div>
        </template>
      </form>

      <LeadMatches v-if="!isCall" :lead-id="lead.id" :search="lead.search" :busy="busy" @retry="retry" />

      <form class="card form contact" :data-test="isCall ? 'lead-contact' : 'lead-details'" @submit.prevent="saveDetails">
        <h3>{{ t(isCall ? 'assistant.lead.contact' : 'assistant.lead.details') }}</h3>
        <div class="field">
          <label for="d-name">{{ t('assistant.lead.name') }}</label>
          <input id="d-name" v-model="details.name" class="input" autocomplete="off" />
          <p v-if="fieldErrors.name" class="error-text">{{ t(fieldErrors.name) }}</p>
        </div>
        <div class="field">
          <label for="d-phone">{{ t('assistant.lead.phone') }}</label>
          <input id="d-phone" v-model="details.phone" class="input" dir="ltr" inputmode="tel" autocomplete="off" />
          <p v-if="fieldErrors.phone" class="error-text">{{ t(fieldErrors.phone) }}</p>
        </div>
        <div v-if="!isCall" class="field">
          <label for="d-channel">{{ t('assistant.lead.channel') }}</label>
          <select id="d-channel" v-model="details.channel" class="input">
            <option v-for="c in ['whatsapp', 'call', 'other']" :key="c" :value="c">{{ t(`assistant.channel.${c}`) }}</option>
          </select>
        </div>
        <div v-if="!isCall" class="field">
          <label for="d-owner">{{ t('assistant.lead.owner') }}</label>
          <select id="d-owner" v-model="details.ownerUserId" class="input" data-test="lead-owner">
            <option value="">{{ t('assistant.lead.noOwner') }}</option>
            <option v-for="m in team" :key="m.userId" :value="m.userId">{{ m.name }}</option>
          </select>
          <p v-if="fieldErrors.ownerUserId" class="error-text">{{ t(fieldErrors.ownerUserId) }}</p>
        </div>
        <div v-if="!isCall" class="field">
          <label for="d-follow">{{ t('assistant.lead.followUp') }}</label>
          <input id="d-follow" v-model="details.followUpOn" type="date" class="input" dir="ltr" data-test="lead-follow-up" />
        </div>
        <div v-if="!isCall" class="field">
          <label for="d-note">{{ t('assistant.lead.note') }}</label>
          <textarea id="d-note" v-model="details.note" class="input" rows="3" dir="auto" />
          <p v-if="fieldErrors.note" class="error-text">{{ t(fieldErrors.note) }}</p>
        </div>
        <button type="submit" class="btn btn-primary" :disabled="busy" data-test="lead-contact-save">{{ t('assistant.lead.saveDetails') }}</button>
        <p v-if="saved" class="muted" role="status">{{ t('assistant.lead.saved') }}</p>
      </form>
    </template>
  </section>
</template>

<style scoped>
.lead {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.head {
  display: flex;
  align-items: center;
  gap: 12px;
}

.head h2 {
  margin: 0;
}

.actions,

.badge.warn {
  background: var(--amber-tint, #fdf0d5);
  color: var(--amber, #8a5a00);
}

.badge {
  padding: 2px 10px;
  border-radius: 999px;
  background: var(--sea-tint);
  color: var(--sea);
  font-size: 13px;
  white-space: nowrap;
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
  background: var(--surface, #fff);
  border: 1px solid var(--line);
}

.bubble.team {
  align-self: flex-end;
  background: var(--sea-tint);
  border-color: transparent;
}

.said {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.form {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.section {
  margin: 0;
}

.form h3 {
  margin: 0;
}



.small {
  font-size: 13px;
}
</style>
