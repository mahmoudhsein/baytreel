<script setup lang="ts">
import EmptyState from '@/core/components/EmptyState.vue'
import { useRoute } from 'vue-router'
import ListingThumb from '@/core/listings/ListingThumb.vue'
import { computed, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  bulkApprove,
  getDuplicates,
  getQueue,
  NO_AGENT,
  undoBulk,
  type BulkApproveResult,
  type QueuePage,
} from '@/api/fix'
import {
  getFindingSummary,
  type FindingKind,
  type FindingSeverity,
  type FindingSummary,
} from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'
import { kindBadge } from '@/core/listings/findings'

/**
 * Every listing with open findings (architecture §5, step 4), worst first, filtered by kind, severity,
 * check and, when the agency's REFs name agents, agent; the review home's "See the listings" opens it filtered to one issue group. A row opens
 * the listing review.
 */
const { t, te, locale } = useI18n()
const route = useRoute()
const auth = useAuthStore()

const kinds: FindingKind[] = ['confirmed', 'likely', 'verify']
const severities: FindingSeverity[] = ['serious', 'missing', 'polish']

const queryKind = typeof route.query.kind === 'string' ? route.query.kind : ''
const kind = ref<FindingKind | ''>(
  (kinds as string[]).includes(queryKind) ? (queryKind as FindingKind) : '',
)
const severity = ref<FindingSeverity | ''>('')
const code = ref(typeof route.query.code === 'string' ? route.query.code : '')
/** '' all, 'yes' read by the AI review, 'no' not yet. */
const aiReviewed = ref<'' | 'yes' | 'no'>('')
/** '' anyone, 'me' assigned to the reader, 'none' assigned to nobody. */
const assigned = ref<'' | 'me' | 'none'>(route.query.assigned === 'me' ? 'me' : '')
/** '' every agent, an agent code, or NO_AGENT. */
const agent = ref(typeof route.query.agent === 'string' ? route.query.agent : '')
const page = ref(1)

const queue = ref<QueuePage | null>(null)
const summary = ref<FindingSummary | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)

/** Filters can change while a page loads; only the latest request's answer is shown. */
let latest = 0

async function load() {
  const request = ++latest
  loading.value = true
  errorKey.value = null
  try {
    const result = await getQueue({
      kind: kind.value || undefined,
      severity: severity.value || undefined,
      code: code.value || undefined,
      aiReviewed: aiReviewed.value ? aiReviewed.value === 'yes' : undefined,
      agent: agent.value || undefined,
      assigned: assigned.value || undefined,
      page: page.value,
    })
    if (request === latest) queue.value = result
  } catch (error) {
    if (request === latest) errorKey.value = errorMessageKey(error)
  } finally {
    if (request === latest) loading.value = false
  }
}

/** Possible-duplicate groups waiting for a decision: one decision each, so the link counts groups, not listings. */
const duplicateGroups = ref(0)

async function loadSummary() {
  try {
    summary.value = await getFindingSummary()
    const listings = (summary.value?.counts ?? [])
      .filter((c) => c.checkCode === 'near_duplicate')
      .reduce((sum, c) => sum + c.count, 0)
    duplicateGroups.value = listings > 0 ? (await getDuplicates()).length : 0
  } catch {
    // The counts are a help; the queue below still works without them.
  }
}

onMounted(loadSummary)

watch([kind, severity, code, aiReviewed, agent, assigned], () => {
  page.value = 1
  void load()
})
watch(page, () => void load(), { immediate: true })

/** Open findings per kind, for the chips. */
const kindCounts = computed(() => {
  const counts: Record<FindingKind, number> = { confirmed: 0, likely: 0, verify: 0 }
  for (const c of summary.value?.counts ?? []) counts[c.kind] += c.count
  return counts
})

const duplicateCount = computed(() => duplicateGroups.value)

const openTotal = computed(() => (summary.value?.counts ?? []).reduce((sum, c) => sum + c.count, 0))

/** Checks that have open findings, most first. */
const checks = computed(() => {
  const byCode = new Map<string, number>()
  for (const c of summary.value?.counts ?? [])
    byCode.set(c.checkCode, (byCode.get(c.checkCode) ?? 0) + c.count)
  return [...byCode.entries()]
    .sort((a, b) => b[1] - a[1])
    .map(([value, count]) => ({ value, count }))
})

const checkName = (value: string) =>
  te(`fix.checks.${value}`) ? t(`fix.checks.${value}`) : value.replace(/_/g, ' ')

const pages = computed(() =>
  queue.value ? Math.max(1, Math.ceil(queue.value.total / queue.value.pageSize)) : 1,
)

const range = computed(() => {
  const q = queue.value
  if (!q || q.total === 0) return ''
  const from = (q.page - 1) * q.pageSize + 1
  return t('fix.queue.range', {
    from: formatNumber(from, locale.value),
    to: formatNumber(from + q.items.length - 1, locale.value),
    total: formatNumber(q.total, locale.value),
  })
})

function toggleKind(value: FindingKind) {
  kind.value = kind.value === value ? '' : value
}

const filtered = computed(
  () =>
    !!(
      kind.value ||
      severity.value ||
      code.value ||
      aiReviewed.value ||
      agent.value ||
      assigned.value
    ),
)

/** Everyone else in the review right now, for "Maya is reviewing too". */
const reviewingText = computed(() => {
  const names = (queue.value?.reviewing ?? []).map((m) => m.name ?? t('fix.comments.someone'))
  if (names.length === 0) return ''
  return t(
    'fix.queue.reviewingToo',
    { names: names.join(t('fix.assignment.separator')) },
    names.length,
  )
})

/** Agents named in the queue's REFs; the filter shows only when there are some. */
const agents = computed(() => queue.value?.agents ?? [])

/**
 * Bulk approval (architecture §5): only confirmed findings of one check, by owners and managers.
 * The count shown is sent back, so the server refuses if findings changed in the meantime.
 */
const bulkCount = computed(() =>
  kind.value === 'confirmed' && code.value
    ? (summary.value?.counts ?? [])
        .filter((c) => c.kind === 'confirmed' && c.checkCode === code.value)
        .reduce((sum, c) => sum + c.count, 0)
    : 0,
)
const confirming = ref(false)
const bulkBusy = ref(false)
const bulkError = ref<string | null>(null)
const lastBulk = ref<BulkApproveResult | null>(null)
const bulkNote = ref<string | null>(null)

watch([kind, code], () => {
  confirming.value = false
  bulkError.value = null
})

async function runBulk() {
  bulkBusy.value = true
  bulkError.value = null
  bulkNote.value = null
  try {
    lastBulk.value = await bulkApprove(code.value, bulkCount.value)
    confirming.value = false
  } catch (error) {
    bulkError.value = errorMessageKey(error)
  } finally {
    bulkBusy.value = false
  }
  await Promise.all([loadSummary(), load()])
}

async function undoLastBulk() {
  if (!lastBulk.value) return
  bulkBusy.value = true
  bulkError.value = null
  try {
    await undoBulk(lastBulk.value.batchId)
    lastBulk.value = null
    bulkNote.value = t('fix.queue.bulk.undone')
  } catch (error) {
    bulkError.value = errorMessageKey(error)
  } finally {
    bulkBusy.value = false
  }
  await Promise.all([loadSummary(), load()])
}

function clearFilters() {
  kind.value = ''
  severity.value = ''
  code.value = ''
  aiReviewed.value = ''
  agent.value = ''
  assigned.value = ''
}
</script>

<template>
  <div class="stack">
    <RouterLink :to="{ name: 'fix-queue' }" class="back small">
      <AppIcon name="back" small />{{ t('fix.group.back') }}
    </RouterLink>

    <div v-if="summary" class="card summary" data-test="summary">
      <div>
        <div class="muted small">{{ t('fix.queue.toReview') }}</div>
        <strong class="big num">{{ formatNumber(summary.listings, locale) }}</strong>
        <span class="muted unit">{{ t('fix.queue.listings') }}</span>
      </div>
      <div>
        <div class="muted small">{{ t('fix.queue.openFindings') }}</div>
        <strong class="big num">{{ formatNumber(openTotal, locale) }}</strong>
      </div>
      <RouterLink
        v-if="duplicateCount > 0"
        :to="{ name: 'fix-duplicates' }"
        class="btn btn-small duplicates"
        data-test="duplicates-link"
      >
        <AppIcon name="users" small />{{
          t('fix.queue.duplicatesLink', { n: formatNumber(duplicateCount, locale) })
        }}
      </RouterLink>
      <RouterLink
        :to="{ name: 'fix-exports' }"
        :class="['btn', 'btn-small', { export: duplicateCount === 0 }]"
        data-test="exports-link"
      >
        <AppIcon name="download" small />{{ t('fix.exports.open') }}
      </RouterLink>
      <p class="hint">{{ t('fix.queue.hint') }}</p>
    </div>

    <div class="row wrap filters">
      <div class="chips" role="group" :aria-label="t('fix.queue.kind')">
        <button
          v-for="value in kinds"
          :key="value"
          type="button"
          :class="['chip', { on: kind === value }]"
          :aria-pressed="kind === value"
          :data-test="`kind-${value}`"
          @click="toggleKind(value)"
        >
          {{ t(`findings.kinds.${value}`) }}
          <span v-if="summary" class="muted num">{{
            formatNumber(kindCounts[value], locale)
          }}</span>
        </button>
      </div>
      <span class="spacer"></span>
      <select
        v-model="severity"
        class="input select"
        :aria-label="t('fix.queue.severity')"
        data-test="severity"
      >
        <option value="">{{ t('fix.queue.allSeverities') }}</option>
        <option v-for="value in severities" :key="value" :value="value">
          {{ t(`findings.severities.${value}`) }}
        </option>
      </select>
      <select
        v-model="code"
        class="input select"
        :aria-label="t('fix.queue.check')"
        data-test="check"
      >
        <option value="">{{ t('fix.queue.allChecks') }}</option>
        <option v-for="check in checks" :key="check.value" :value="check.value">
          {{ checkName(check.value) }} ({{ formatNumber(check.count, locale) }})
        </option>
      </select>
      <select
        v-model="aiReviewed"
        class="input select"
        :aria-label="t('fix.queue.aiReviewed.label')"
        data-test="ai-reviewed"
      >
        <option value="">{{ t('fix.queue.aiReviewed.all') }}</option>
        <option value="yes">{{ t('fix.queue.aiReviewed.yes') }}</option>
        <option value="no">{{ t('fix.queue.aiReviewed.no') }}</option>
      </select>
      <select
        v-model="assigned"
        class="input select"
        :aria-label="t('fix.queue.assigned.label')"
        data-test="assigned"
      >
        <option value="">{{ t('fix.queue.assigned.all') }}</option>
        <option value="me">{{ t('fix.queue.assigned.me') }}</option>
        <option value="none">{{ t('fix.queue.assigned.none') }}</option>
      </select>
      <select
        v-if="agents.length > 0"
        v-model="agent"
        class="input select"
        :aria-label="t('fix.queue.agent.label')"
        data-test="agent"
      >
        <option value="">{{ t('fix.queue.agent.all') }}</option>
        <option
          v-for="a in agents"
          :key="a.agent ?? NO_AGENT"
          :value="a.agent ?? NO_AGENT"
          :dir="a.agent ? 'ltr' : undefined"
        >
          {{ a.agent ?? t('fix.queue.agent.none') }} ({{ formatNumber(a.listings, locale) }})
        </option>
      </select>
    </div>

    <div v-if="lastBulk" class="banner banner-ok" data-test="bulk-done">
      <AppIcon name="check" />
      <span class="spacer">{{
        t('fix.queue.bulk.done', { n: formatNumber(lastBulk.approved, locale) })
      }}</span>
      <button
        type="button"
        class="btn btn-small btn-ghost"
        :disabled="bulkBusy"
        data-test="bulk-undo"
        @click="undoLastBulk"
      >
        {{ t('fix.queue.bulk.undo') }}
      </button>
    </div>
    <p v-else-if="bulkNote" class="banner banner-sea" data-test="bulk-note">{{ bulkNote }}</p>
    <div v-if="auth.canManageAgency && bulkCount > 0" class="card bulk stack" data-test="bulk">
      <strong>{{
        t('fix.queue.bulk.title', {
          n: formatNumber(bulkCount, locale),
          check: checkName(code),
        })
      }}</strong>
      <p class="muted small">{{ t('fix.queue.bulk.body') }}</p>
      <p v-if="bulkError" class="error-text" role="alert">{{ t(bulkError) }}</p>
      <div class="row wrap actions">
        <template v-if="confirming">
          <span class="small">{{
            t('fix.queue.bulk.confirm', { n: formatNumber(bulkCount, locale) })
          }}</span>
          <button
            type="button"
            class="btn btn-small btn-ok"
            :disabled="bulkBusy"
            data-test="bulk-confirm"
            @click="runBulk"
          >
            <AppIcon name="check" small />{{
              t('fix.queue.bulk.confirmYes', { n: formatNumber(bulkCount, locale) })
            }}
          </button>
          <button type="button" class="btn btn-small btn-ghost" @click="confirming = false">
            {{ t('admin.cancel') }}
          </button>
        </template>
        <button
          v-else
          type="button"
          class="btn btn-small btn-ok"
          :disabled="bulkBusy"
          data-test="bulk-approve"
          @click="confirming = true"
        >
          <AppIcon name="check" small />{{
            t('fix.queue.bulk.approveAll', { n: formatNumber(bulkCount, locale) })
          }}
        </button>
      </div>
    </div>

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading && !queue" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState
      v-else-if="queue && queue.items.length === 0"
      class="card"
      icon="check"
      :text="filtered ? t('fix.queue.emptyFiltered') : t('fix.queue.empty')"
      data-test="empty"
    >
      <button v-if="filtered" type="button" class="btn btn-small" @click="clearFilters">
        {{ t('fix.queue.clearFilters') }}
      </button>
    </EmptyState>
    <ul v-else-if="queue" class="card list" data-test="queue">
      <li v-for="item in queue.items" :key="item.listingId">
        <RouterLink
          :to="{ name: 'fix-review', params: { id: item.listingId } }"
          class="item"
          :data-test="`queue-${item.listingId}`"
        >
          <ListingThumb :src="item.photoUrl" />
          <span class="text">
            <strong
              ><bdi>{{ item.title || t('listings.untitled') }}</bdi></strong
            >
            <span class="row wrap tags">
              <bdi v-if="item.ref" class="ref ltr">{{ item.ref }}</bdi>
              <span v-if="item.serious" class="badge badge-bad">
                {{ t('fix.queue.countSerious', { n: item.serious }) }}
              </span>
              <span v-if="item.missing" class="badge badge-amber">
                {{ t('fix.queue.countMissing', { n: item.missing }) }}
              </span>
              <span v-if="item.polish" class="badge">
                {{ t('fix.queue.countPolish', { n: item.polish }) }}
              </span>
              <span v-if="item.aiReviewed" class="badge badge-sea" data-test="ai-reviewed-tag">
                <AppIcon name="sparkle" small />{{ t('fix.queue.aiReviewed.tag') }}
              </span>
              <span
                v-if="item.assignedToUserId"
                :class="['badge', { 'badge-sea': item.assignedToUserId === auth.me?.id }]"
                data-test="assignee"
              >
                <AppIcon name="users" small />{{
                  item.assignedToUserId === auth.me?.id
                    ? t('fix.queue.assignedYou')
                    : (item.assignedToName ?? t('fix.comments.someone'))
                }}
              </span>
            </span>
          </span>
        </RouterLink>
      </li>
    </ul>

    <div v-if="queue && queue.total > 0" class="row small muted pager">
      <span data-test="range">{{ range }}</span>
      <span class="spacer"></span>
      <span v-if="reviewingText" class="reviewing" data-test="reviewing">{{ reviewingText }}</span>
      <button
        type="button"
        class="btn btn-small"
        :disabled="page <= 1 || loading"
        data-test="prev"
        @click="page--"
      >
        {{ t('listings.previous') }}
      </button>
      <button
        type="button"
        class="btn btn-small"
        :disabled="page >= pages || loading"
        data-test="next"
        @click="page++"
      >
        {{ t('listings.next') }}
      </button>
    </div>
    <p v-if="kind" class="hint">
      <span :class="['badge', kindBadge[kind]]">{{ t(`findings.kinds.${kind}`) }}</span>
      {{ t(`fix.queue.kindHint.${kind}`) }}
    </p>
  </div>
</template>

<style scoped>
.back {
  display: inline-flex;
  gap: 6px;
  align-items: center;
  align-self: flex-start;
  color: var(--sea);
  text-decoration: none;
}

.summary {
  display: flex;
  flex-wrap: wrap;
  gap: 12px 32px;
  align-items: flex-end;
}

.summary .hint {
  flex-basis: 100%;
  margin: 0;
}

.big {
  font-size: 24px;
}

.unit {
  margin-inline-start: 6px;
}

.export,
.duplicates {
  margin-inline-start: auto;
}

.filters {
  gap: 8px;
}

.select {
  inline-size: auto;
  min-height: 38px;
  padding-block: 6px;
  font-size: 15px;
}

.list {
  margin: 0;
  padding: 4px 12px;
  list-style: none;
}

.list li + li {
  border-block-start: 1px solid var(--line);
}

.item {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 12px 0;
  color: var(--ink);
  text-decoration: none;
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 4px;
  min-inline-size: 0;
}

.text strong {
  display: -webkit-box;
  overflow: hidden;
  font-weight: 600;
  overflow-wrap: anywhere;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
}

.tags {
  gap: 6px;
}

.ref {
  color: var(--soft);
  font-size: 13px;
  font-weight: 600;
}

.go {
  flex: none;
  color: var(--soft);
}

.pager {
  gap: 8px;
}

.reviewing {
  color: var(--sea);
}

.bulk {
  border-inline-start: 4px solid var(--ok);
}

.bulk p {
  margin: 0;
}

.actions {
  gap: 6px;
  align-items: center;
}
</style>
