<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { getQueue, type QueuePage } from '@/api/fix'
import {
  getFindingSummary,
  type FindingKind,
  type FindingSeverity,
  type FindingSummary,
} from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatNumber } from '@/core/format'
import { kindBadge } from '@/core/listings/findings'

/**
 * The team-shared review queue (architecture §5, step 4): listings with open findings, worst
 * first, filtered by kind, severity and check. A row opens the listing review.
 */
const { t, te, locale } = useI18n()

const kinds: FindingKind[] = ['confirmed', 'likely', 'verify']
const severities: FindingSeverity[] = ['serious', 'missing', 'polish']

const kind = ref<FindingKind | ''>('')
const severity = ref<FindingSeverity | ''>('')
const code = ref('')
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
      page: page.value,
    })
    if (request === latest) queue.value = result
  } catch (error) {
    if (request === latest) errorKey.value = errorMessageKey(error)
  } finally {
    if (request === latest) loading.value = false
  }
}

onMounted(async () => {
  try {
    summary.value = await getFindingSummary()
  } catch {
    // The counts are a help; the queue below still works without them.
  }
})

watch([kind, severity, code], () => {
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

const filtered = computed(() => !!(kind.value || severity.value || code.value))

function clearFilters() {
  kind.value = ''
  severity.value = ''
  code.value = ''
}
</script>

<template>
  <div class="stack">
    <div v-if="summary" class="card summary" data-test="summary">
      <div>
        <div class="muted small">{{ t('fix.queue.toReview') }}</div>
        <strong class="big num">{{ formatNumber(summary.listings, locale) }}</strong>
        <span class="muted"> {{ t('fix.queue.listings') }}</span>
      </div>
      <div>
        <div class="muted small">{{ t('fix.queue.openFindings') }}</div>
        <strong class="big num">{{ formatNumber(openTotal, locale) }}</strong>
      </div>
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
    </div>

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading && !queue" class="muted">{{ t('admin.loading') }}</p>
    <div v-else-if="queue && queue.items.length === 0" class="empty" data-test="empty">
      <AppIcon name="check" />
      <p>{{ filtered ? t('fix.queue.emptyFiltered') : t('fix.queue.empty') }}</p>
      <button v-if="filtered" type="button" class="btn btn-small" @click="clearFilters">
        {{ t('fix.queue.clearFilters') }}
      </button>
    </div>
    <ul v-else-if="queue" class="card list" data-test="queue">
      <li v-for="item in queue.items" :key="item.listingId">
        <RouterLink
          :to="{ name: 'fix-review', params: { id: item.listingId } }"
          class="item"
          :data-test="`queue-${item.listingId}`"
        >
          <span class="text">
            <strong dir="auto">{{ item.title || t('listings.untitled') }}</strong>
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
            </span>
          </span>
        </RouterLink>
      </li>
    </ul>

    <div v-if="queue && queue.total > 0" class="row small muted pager">
      <span data-test="range">{{ range }}</span>
      <span class="spacer"></span>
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
  overflow: hidden;
  font-weight: 600;
  text-overflow: ellipsis;
  white-space: nowrap;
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
</style>
