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
import { errorMessageKey, applyApiError } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime, formatNumber } from '@/core/format'

/** The lead book (docs/assistant-plan.md, step 1): everyone who got in touch, and where each one stands. */
const { t, locale } = useI18n()
const router = useRouter()

const overview = ref<LeadsOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const formErrorKey = ref<string | null>(null)
const filter = ref<LeadStatus | null>(null)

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
const items = computed(() =>
  (overview.value?.items ?? [])
    .filter((l) => (filter.value ? l.status === filter.value : l.status !== 'closed')),
)

function toggle(status: LeadStatus) {
  filter.value = filter.value === status ? null : status
}

/** A phone is optional; when typed it needs 7 to 15 digits (the API does the exact check). */
function phoneLooksValid(value: string): boolean {
  const v = value.trim()
  if (!v) return true
  if (!/^\+?[\d\s().-]+$/.test(v)) return false
  const digits = v.replace(/\D/g, '').length
  return digits >= 7 && digits <= 15
}

async function save() {
  formErrorKey.value = null
  fieldErrors.value = {}
  if (!phoneLooksValid(form.value.phone)) {
    fieldErrors.value = { phone: 'validation.invalid_phone' }
    return
  }
  busy.value = true
  try {
    const lead = await createLead({ ...form.value })
    await router.push({ name: 'assistant-lead', params: { id: lead.id } })
  } catch (e) {
    applyApiError(e, fieldErrors, formErrorKey, ['name', 'phone', 'message'])
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  try {
    overview.value = await getLeads()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="leads">
    <p v-if="errorKey" class="error-text" role="alert" data-test="leads-error">{{ t(errorKey) }}</p>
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
          <p v-if="fieldErrors.name" class="error-text">{{ t(fieldErrors.name) }}</p>
        </div>
        <div class="field">
          <label for="lead-phone">{{ t('assistant.lead.phone') }}</label>
          <input id="lead-phone" v-model="form.phone" class="input" dir="ltr" inputmode="tel" autocomplete="off" />
          <p v-if="fieldErrors.phone" class="error-text" data-test="lead-phone-error">{{ t(fieldErrors.phone) }}</p>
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
          <p v-if="fieldErrors.message" class="error-text">{{ t(fieldErrors.message) }}</p>
        </div>
        <p v-if="formErrorKey" class="error-text" role="alert" data-test="lead-form-error">{{ t(formErrorKey) }}</p>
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
