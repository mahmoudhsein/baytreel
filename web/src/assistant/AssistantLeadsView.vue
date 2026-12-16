<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  createLead,
  getLeads,
  type LeadChannel,
  type LeadStatus,
  type LeadsOverview,
} from '@/api/assistant'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime, formatNumber } from '@/core/format'

/** The lead book (docs/assistant-plan.md, step 1): everyone who got in touch, and where each one stands. */
const { t, locale } = useI18n()
const router = useRouter()

const overview = ref<LeadsOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const filter = ref<LeadStatus | null>(null)
type TodayFilter = 'mine' | 'due' | 'stale'
const todayFilter = ref<TodayFilter | null>(null)

/** The reader's own calendar day, so "due today" follows their clock. */
function localDay(): string {
  const d = new Date()
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
}

const adding = ref(false)
const busy = ref(false)
const form = ref({ name: '', phone: '', channel: 'whatsapp' as LeadChannel, message: '' })
const fieldErrors = ref<Record<string, string>>({})

const filters = computed(() => {
  const c = overview.value?.counts
  return [
    { status: 'new' as const, count: c?.new ?? 0 },
    { status: 'waiting' as const, count: c?.waiting ?? 0 },
    { status: 'closed' as const, count: c?.closed ?? 0 },
  ]
})
const todayChips = computed(() => {
  const c = overview.value?.today
  return [
    { key: 'mine' as const, count: c?.mine ?? 0 },
    { key: 'due' as const, count: c?.due ?? 0 },
    { key: 'stale' as const, count: c?.stale ?? 0 },
  ]
})
const items = computed(() =>
  (overview.value?.items ?? [])
    .filter((l) => (filter.value ? l.status === filter.value : l.status !== 'closed'))
    .filter((l) => !todayFilter.value || (l.status !== 'closed' && !!l[todayFilter.value])),
)

function toggleToday(key: TodayFilter) {
  todayFilter.value = todayFilter.value === key ? null : key
}

function toggle(status: LeadStatus) {
  filter.value = filter.value === status ? null : status
}

async function save() {
  busy.value = true
  errorKey.value = null
  fieldErrors.value = {}
  try {
    const lead = await createLead({ ...form.value })
    await router.push({ name: 'assistant-lead', params: { id: lead.id } })
  } catch (e) {
    fieldErrors.value = fieldErrorKeys(e)
    if (!Object.keys(fieldErrors.value).length) errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  try {
    overview.value = await getLeads(localDay())
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="leads">
    <p v-if="errorKey" class="error" role="alert" data-test="leads-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
      <div class="top">
        <button type="button" class="btn btn-primary" data-test="leads-new" @click="adding = !adding">
          <AppIcon name="plus" small />{{ t('assistant.leads.new') }}
        </button>
      </div>

      <form v-if="adding" class="card form" data-test="lead-form" @submit.prevent="save">
        <div class="field">
          <label for="lead-name">{{ t('assistant.lead.name') }}</label>
          <input id="lead-name" v-model="form.name" class="input" autocomplete="off" />
          <p v-if="fieldErrors.name" class="error">{{ t(fieldErrors.name) }}</p>
        </div>
        <div class="field">
          <label for="lead-phone">{{ t('assistant.lead.phone') }}</label>
          <input id="lead-phone" v-model="form.phone" class="input" dir="ltr" inputmode="tel" autocomplete="off" />
          <p v-if="fieldErrors.phone" class="error" data-test="lead-phone-error">{{ t(fieldErrors.phone) }}</p>
        </div>
        <div class="field">
          <label for="lead-channel">{{ t('assistant.lead.channel') }}</label>
          <select id="lead-channel" v-model="form.channel" class="input">
            <option v-for="c in ['whatsapp', 'call', 'other']" :key="c" :value="c">
              {{ t(`assistant.channel.${c}`) }}
            </option>
          </select>
        </div>
        <div class="field">
          <label for="lead-message">{{ t('assistant.leads.firstMessage') }}</label>
          <textarea id="lead-message" v-model="form.message" class="input" rows="4" dir="auto" data-test="lead-message" />
          <p class="muted small">{{ t('assistant.leads.firstMessageHint') }}</p>
          <p v-if="fieldErrors.message" class="error">{{ t(fieldErrors.message) }}</p>
        </div>
        <button type="submit" class="btn btn-primary" :disabled="busy" data-test="lead-save">
          {{ t('assistant.leads.save') }}
        </button>
      </form>

      <div class="chips" role="group">
        <button
          v-for="f in filters"
          :key="f.status"
          type="button"
          class="chip"
          :class="{ on: filter === f.status }"
          :aria-pressed="filter === f.status"
          :data-test="`leads-filter-${f.status}`"
          @click="toggle(f.status)"
        >
          {{ t(`assistant.status.${f.status}`) }} <bdi>{{ formatNumber(f.count, locale) }}</bdi>
        </button>
      </div>

      <div class="chips today" role="group" :aria-label="t('assistant.today.title')" data-test="leads-today">
        <button
          v-for="c in todayChips"
          :key="c.key"
          type="button"
          class="chip"
          :class="{ on: todayFilter === c.key }"
          :aria-pressed="todayFilter === c.key"
          :data-test="`leads-today-${c.key}`"
          @click="toggleToday(c.key)"
        >
          {{ t(`assistant.today.${c.key}`) }} <bdi>{{ formatNumber(c.count, locale) }}</bdi>
        </button>
      </div>

      <ul v-if="items.length" class="list" data-test="leads-list">
        <li v-for="l in items" :key="l.id">
          <RouterLink :to="{ name: 'assistant-lead', params: { id: l.id } }" class="card item" :data-test="`lead-${l.id}`">
            <span class="text">
              <b>{{ l.name ?? t('assistant.lead.numbered', { number: formatNumber(l.number, locale) }) }}</b>
              <span v-if="l.lastMessage" class="preview muted small" dir="auto">{{ l.lastMessage }}</span>
              <span class="muted small">
                {{ t(`assistant.channel.${l.channel}`) }} · {{ formatDateTime(l.lastActivityAt, locale) }}
              </span>
              <span v-if="l.ownerName || l.followUpOn" class="muted small" data-test="lead-owner">
                <template v-if="l.ownerName">{{ l.ownerName }}</template>
                <template v-if="l.ownerName && l.followUpOn"> · </template>
                <template v-if="l.followUpOn">{{ t('assistant.lead.followUpShort', { date: l.followUpOn }) }}</template>
              </span>
            </span>
            <span v-if="l.needsAgent" class="badge warn" data-test="lead-unassigned">{{ t('assistant.lead.unassigned') }}</span>
            <span class="badge" :class="l.status">{{ t(`assistant.status.${l.status}`) }}</span>
          </RouterLink>
        </li>
      </ul>
      <EmptyState v-else icon="user" :text="t('assistant.leads.empty')" data-test="leads-empty" />
    </template>
  </section>
</template>

<style scoped>
.leads {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.top {
  display: flex;
  justify-content: flex-start;
}

.form {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.chips {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.chip {
  padding: 6px 12px;
  border: 1px solid var(--line);
  border-radius: 999px;
  background: var(--surface, #fff);
  color: var(--ink);
  font: inherit;
  font-size: 14px;
  cursor: pointer;
}

.chip.on {
  border-color: var(--sea);
  background: var(--sea-tint);
  color: var(--sea);
  font-weight: 600;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.item {
  color: inherit;
  text-decoration: none;
  display: flex;
  align-items: center;
  gap: 12px;
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-inline-size: 0;
}

.preview {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.badge {
  padding: 2px 10px;
  border-radius: 999px;
  background: var(--sea-tint);
  color: var(--sea);
  font-size: 13px;
  white-space: nowrap;
}

.small {
  font-size: 13px;
}
</style>
