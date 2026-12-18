<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, onMounted, ref } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { createLead, getLeads, type LeadStatus, type LeadsOverview } from '@/api/assistant'
import { errorMessageKey, applyApiError } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime, formatNumber } from '@/core/format'
import AssistantLeadView from './AssistantLeadView.vue'

/** The lead book (docs/assistant-plan.md, step 1): everyone who got in touch, and where each one stands. */
const { t, locale } = useI18n()
const router = useRouter()
const route = useRoute()
/** The lead open in the middle and side panels; none on the bare list. */
const openId = computed(() => (typeof route.params.id === 'string' ? route.params.id : null))
const query = ref('')

const overview = ref<LeadsOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const formErrorKey = ref<string | null>(null)
/** New is selected when the page opens; pressing it again shows every open lead. */
const filter = ref<LeadStatus | null>('new')

const adding = ref(false)
const busy = ref(false)
const form = ref({ name: '', phone: '', message: '' })
const fieldErrors = ref<Record<string, string>>({})

const filters = computed(() => {
  const c = overview.value?.counts
  return [
    { status: 'new' as const, count: c?.new ?? 0 },
    { status: 'waiting' as const, count: c?.waiting ?? 0 },
    { status: 'closed' as const, count: c?.closed ?? 0 },
  ]
})
/** A phone as bare digits, with a leading 00 or + dropped, so "+961 3-123 456" and "009613123456" compare equal. */
function phoneDigits(value: string | null | undefined): string {
  return (value ?? '').replace(/\D/g, '').replace(/^00/, '')
}
/** What a typed phone is compared on: the digits, without a local leading 0 (03 123 456 finds +961 3 123 456). */
function typedPhone(value: string): string {
  const v = value.trim()
  if (!/^[\d\s+().-]+$/.test(v)) return ''
  const d = phoneDigits(v)
  return /^0\d/.test(d) && !v.replace(/[^\d+]/g, '').startsWith('00') ? d.slice(1) : d
}
const items = computed(() => {
  const q = query.value.trim().toLowerCase()
  const digits = typedPhone(query.value)
  return (overview.value?.items ?? [])
    .filter((l) => (filter.value ? l.status === filter.value : l.status !== 'closed'))
    .filter(
      (l) =>
        !q ||
        (l.name ?? '').toLowerCase().includes(q) ||
        (l.lastMessage ?? '').toLowerCase().includes(q) ||
        (l.ownerName ?? '').toLowerCase().includes(q) ||
        (l.refs ?? []).some((r) => r.toLowerCase().includes(q)) ||
        (l.areas ?? []).some((a) => a.toLowerCase().includes(q)) ||
        (digits.length >= 3 && phoneDigits(l.phone).includes(digits)) ||
        String(l.number) === q,
    )
})

function initials(name: string | null): string {
  return (name ?? '')
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((w) => Array.from(w)[0] ?? '')
    .join('')
    .toUpperCase()
}

/** Reloads the list after a change on the open lead (its status or last message moved). */
async function refresh() {
  try {
    overview.value = await getLeads()
  } catch {
    // The open lead reports its own errors; the list keeps what it had.
  }
}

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
  if (!form.value.phone.trim() && !form.value.name.trim() && !form.value.message.trim()) {
    fieldErrors.value = { phone: 'validation.lead_empty' }
    return
  }
  busy.value = true
  try {
    const lead = await createLead({ ...form.value, channel: 'call' })
    adding.value = false
    form.value = { name: '', phone: '', message: '' }
    await refresh()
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
  <section class="shell" :class="{ 'has-lead': openId || adding }">
    <p v-if="errorKey" class="error-text" role="alert" data-test="leads-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
      <div class="list-pane card">
        <div class="list-head">
          <h2>{{ t('assistant.leads.title') }}</h2>
          <button
            type="button"
            class="btn btn-primary"
            data-test="leads-new"
            @click="adding = !adding"
          >
            <AppIcon name="plus" small />{{ t('assistant.leads.new') }}
          </button>
        </div>
        <label class="search">
          <AppIcon name="search" small />
          <input
            v-model="query"
            class="input"
            type="search"
            dir="auto"
            :aria-label="t('assistant.leads.searchLabel')"
            data-test="leads-search"
          />
          <InfoTip class="search-tip" :text="t('assistant.leads.searchHint')" />
        </label>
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
            <RouterLink
              :to="{ name: 'assistant-lead', params: { id: l.id } }"
              class="item"
              :class="{ open: l.id === openId }"
              :data-test="`lead-${l.id}`"
            >
              <span class="avatar" aria-hidden="true"
                ><template v-if="initials(l.name)">{{ initials(l.name) }}</template
                ><AppIcon v-else name="user" small
              /></span>
              <span class="text">
                <span class="row">
                  <b dir="auto">{{
                    l.name ??
                    t('assistant.lead.numbered', { number: formatNumber(l.number, locale) })
                  }}</b>
                  <span class="muted small time">{{
                    formatDateTime(l.lastActivityAt, locale)
                  }}</span>
                </span>
                <span v-if="l.lastMessage" class="preview muted small" dir="auto">{{
                  l.lastMessage
                }}</span>
                <span class="row">
                  <span
                    class="badge"
                    :class="
                      l.status === 'waiting'
                        ? 'badge-amber'
                        : l.status === 'closed'
                          ? ''
                          : 'badge-sea'
                    "
                    >{{
                      t(
                        `assistant.status.${l.channel === 'call' && l.status !== 'closed' ? 'open' : l.status}`,
                      )
                    }}</span
                  >
                  <span v-if="l.needsAgent" class="badge badge-amber" data-test="lead-unassigned">{{
                    t('assistant.lead.unassigned')
                  }}</span>
                  <span class="muted small">{{ t(`assistant.channel.${l.channel}`) }}</span>
                </span>
                <span v-if="l.ownerName" class="muted small" data-test="lead-owner">{{
                  l.ownerName
                }}</span>
              </span>
            </RouterLink>
          </li>
        </ul>
        <EmptyState v-else icon="user" :text="t('assistant.leads.empty')" data-test="leads-empty" />
      </div>

      <form v-if="adding" class="card form add-pane" data-test="lead-form" @submit.prevent="save">
        <div class="field">
          <label for="lead-phone">{{ t('assistant.lead.phone') }}</label>
          <input
            id="lead-phone"
            v-model="form.phone"
            class="input"
            dir="ltr"
            inputmode="tel"
            autocomplete="off"
          />
          <p v-if="fieldErrors.phone" class="error-text" data-test="lead-phone-error">
            {{ t(fieldErrors.phone) }}
          </p>
        </div>
        <div class="field">
          <label for="lead-name">{{ t('assistant.lead.name') }}</label>
          <input id="lead-name" v-model="form.name" class="input" autocomplete="off" />
          <p v-if="fieldErrors.name" class="error-text">{{ t(fieldErrors.name) }}</p>
        </div>
        <div class="field">
          <label for="lead-message"
            >{{ t('assistant.leads.firstMessage') }}
            <InfoTip :text="t('assistant.leads.firstMessageHint')"
          /></label>
          <textarea
            id="lead-message"
            v-model="form.message"
            class="input"
            rows="4"
            dir="auto"
            data-test="lead-message"
          />
          <p v-if="fieldErrors.message" class="error-text">{{ t(fieldErrors.message) }}</p>
        </div>
        <p v-if="formErrorKey" class="error-text" role="alert" data-test="lead-form-error">
          {{ t(formErrorKey) }}
        </p>
        <div class="actions">
          <button type="submit" class="btn btn-primary" :disabled="busy" data-test="lead-save">
            {{ t('assistant.leads.save') }}
          </button>
          <button type="button" class="btn" @click="adding = false">
            {{ t('assistant.leads.cancel') }}
          </button>
        </div>
      </form>
      <AssistantLeadView v-else-if="openId" :key="openId" @changed="refresh" />
      <EmptyState
        v-else
        class="pick card"
        icon="list"
        plain
        :text="t('assistant.leads.pick')"
        data-test="leads-pick"
      />
    </template>
  </section>
</template>

<style scoped>
.shell {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 14px;
  align-items: start;
}

/* On a phone one pane at a time: the list, or the open lead. */
.shell.has-lead .list-pane {
  display: none;
}

.list-pane {
  display: flex;
  flex-direction: column;
  gap: 12px;
  min-inline-size: 0;
}

.list-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.list-head h2 {
  margin: 0;
}

.search {
  position: relative;
  display: block;
}

.search > :deep(svg) {
  position: absolute;
  inset-inline-start: 12px;
  inset-block-start: 50%;
  translate: 0 -50%;
  color: var(--soft);
  pointer-events: none;
}

.search .input {
  padding-inline-start: 38px;
  padding-inline-end: 38px;
  text-overflow: ellipsis;
}

.search .search-tip {
  position: absolute;
  inset-inline-end: 12px;
  inset-block-start: 50%;
  translate: 0 -50%;
}

.search .search-tip :deep(.tip) {
  inset-inline-start: auto;
  inset-inline-end: -8px;
  transform: none;
}

.form,
.add-pane {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.actions {
  display: flex;
  gap: 8px;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.item {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  padding: 10px;
  border: 1px solid transparent;
  border-radius: var(--radius-sm);
  color: inherit;
  text-decoration: none;
}

.item:hover {
  background: var(--line2);
}

.item.open {
  border-color: var(--sea);
  background: var(--sea-tint);
}

.avatar {
  display: grid;
  flex: none;
  place-items: center;
  inline-size: 40px;
  block-size: 40px;
  border-radius: 50%;
  background: var(--line2);
  color: var(--sea);
  font-weight: 600;
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 3px;
  min-inline-size: 0;
}

.row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px;
}

.row b {
  flex: 1;
  min-inline-size: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.time {
  white-space: nowrap;
}

/* Two lines, in the text's own direction, so Arabic is never cut at its start. */
.preview {
  display: -webkit-box;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
  line-clamp: 2;
  text-align: start;
  unicode-bidi: plaintext;
  overflow-wrap: anywhere;
}

.pick {
  display: none;
  align-self: stretch;
}

.small {
  font-size: 13px;
}

@media (min-width: 820px) {
  .shell {
    grid-template-columns: 300px minmax(0, 1fr);
  }

  .shell.has-lead .list-pane,
  .pick {
    display: flex;
  }

  .list-pane {
    grid-row: 1 / span 2;
  }

  .shell > :deep(.chat-pane),
  .shell > .add-pane,
  .shell > .pick {
    grid-column: 2;
  }

  .shell > :deep(.side-pane) {
    grid-column: 2;
  }
}

@media (min-width: 1240px) {
  .shell {
    grid-template-columns: 300px minmax(0, 1fr) 320px;
  }

  .list-pane {
    grid-row: 1;
  }

  .shell > :deep(.side-pane) {
    grid-column: 3;
  }

  .shell > .add-pane,
  .shell > .pick {
    grid-column: 2 / span 2;
  }
}
</style>
