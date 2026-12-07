<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  bulkApprove,
  getOverview,
  undoBulk,
  type BulkApproveResult,
  type FixOverview,
} from '@/api/fix'
import type { FindingKind } from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'
import AiReviewCard from './AiReviewCard.vue'
import FixHistory from './FixHistory.vue'
import IssueGroupCard from './IssueGroupCard.vue'
import LiveCard from './LiveCard.vue'
import EngagementCard from './EngagementCard.vue'

/**
 * The Fix review home (architecture §5, step 4): the catalogue at a glance, cleanup progress, and the
 * open findings grouped by issue in three tabs by how sure the checks are. Each group shows one real
 * before and after and opens a one-by-one review; groups bulk approval allows can be approved at once.
 * The team's recent decisions sit beside it with undo.
 */
const { t, locale } = useI18n()
const auth = useAuthStore()

const overview = ref<FixOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const tab = ref<FindingKind>('confirmed')
const history = ref<InstanceType<typeof FixHistory> | null>(null)

let picked = false

async function load() {
  errorKey.value = null
  try {
    overview.value = await getOverview()
    // Open on the first tab that has work, unless the reviewer already chose one.
    if (!picked) {
      tab.value = overview.value.kinds.find((k) => k.count > 0)?.kind ?? 'confirmed'
    }
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(load)

function pick(kind: FindingKind) {
  picked = true
  tab.value = kind
}

const kinds: { kind: FindingKind; icon: 'check' | 'eye' | 'search' }[] = [
  { kind: 'confirmed', icon: 'check' },
  { kind: 'likely', icon: 'eye' },
  { kind: 'verify', icon: 'search' },
]

const countFor = (kind: FindingKind) =>
  overview.value?.kinds.find((k) => k.kind === kind)?.count ?? 0
const groupsFor = (kind: FindingKind) =>
  overview.value?.kinds.find((k) => k.kind === kind)?.groups ?? 0

const groups = computed(() => (overview.value?.groups ?? []).filter((g) => g.kind === tab.value))

const progress = computed(() => overview.value?.progress)
const share = (n: number) =>
  progress.value && progress.value.total > 0 ? `${(n / progress.value.total) * 100}%` : '0%'
const percent = computed(() =>
  progress.value && progress.value.total > 0
    ? Math.floor((progress.value.handled / progress.value.total) * 100)
    : 0,
)

const duplicates = computed(() =>
  (overview.value?.groups ?? [])
    .filter((g) => g.checkCode === 'near_duplicate')
    .reduce((sum, g) => sum + g.count, 0),
)

const lastBulk = ref<BulkApproveResult | null>(null)
const bulkError = ref<string | null>(null)
const bulkBusy = ref(false)

async function approveAll(code: string, kind: FindingKind, count: number) {
  bulkBusy.value = true
  bulkError.value = null
  try {
    lastBulk.value = await bulkApprove(code, count, kind)
  } catch (error) {
    bulkError.value = errorMessageKey(error)
  } finally {
    bulkBusy.value = false
  }
  await refresh()
}

async function undoLastBulk() {
  if (!lastBulk.value) return
  bulkBusy.value = true
  try {
    await undoBulk(lastBulk.value.batchId)
    lastBulk.value = null
  } catch (error) {
    bulkError.value = errorMessageKey(error)
  } finally {
    bulkBusy.value = false
  }
  await refresh()
}

async function refresh() {
  await Promise.all([load(), history.value?.reload()])
}
</script>

<template>
  <div class="overview">
    <EngagementCard />
    <section class="card hero" data-test="hero">
      <p class="eyebrow"><AppIcon name="sparkle" small />{{ t('fix.overview.eyebrow') }}</p>
      <h2 class="headline">{{ t('fix.overview.headline') }}</h2>
      <p class="muted sub">{{ t('fix.overview.sub') }}</p>

      <dl v-if="overview" class="stats" data-test="totals">
        <div>
          <dt>{{ t('fix.overview.checked') }}</dt>
          <dd class="num">{{ formatNumber(overview.totals.listingsChecked, locale) }}</dd>
        </div>
        <div>
          <dt>{{ t('fix.overview.fine') }}</dt>
          <dd class="num ok">{{ formatNumber(overview.totals.listingsFine, locale) }}</dd>
        </div>
        <div>
          <dt>{{ t('fix.overview.withIssues') }}</dt>
          <dd class="num">{{ formatNumber(overview.totals.listingsWithIssues, locale) }}</dd>
        </div>
        <div>
          <dt>{{ t('fix.overview.changes') }}</dt>
          <dd class="num">{{ formatNumber(overview.totals.openChanges, locale) }}</dd>
        </div>
      </dl>

      <div v-if="progress" class="progress" data-test="progress">
        <div class="row wrap progress-head">
          <strong class="small">{{ t('fix.overview.progress') }}</strong>
          <span class="small muted">{{
            t('fix.overview.handled', {
              handled: formatNumber(progress.handled, locale),
              total: formatNumber(progress.total, locale),
            })
          }}</span>
          <span class="spacer"></span>
          <strong class="small num">{{ formatNumber(percent, locale) }}%</strong>
        </div>
        <div
          class="bar"
          role="progressbar"
          :aria-valuenow="progress.handled"
          aria-valuemin="0"
          :aria-valuemax="progress.total"
          :aria-label="t('fix.overview.progress')"
        >
          <span class="seg approved" :style="{ inlineSize: share(progress.approved) }"></span>
          <span class="seg edited" :style="{ inlineSize: share(progress.edited) }"></span>
          <span class="seg rejected" :style="{ inlineSize: share(progress.rejected) }"></span>
        </div>
        <ul class="legend small muted">
          <li>
            <i class="dot approved"></i
            >{{ t('fix.overview.approved', { n: formatNumber(progress.approved, locale) }) }}
          </li>
          <li>
            <i class="dot edited"></i
            >{{ t('fix.overview.edited', { n: formatNumber(progress.edited, locale) }) }}
          </li>
          <li>
            <i class="dot rejected"></i
            >{{ t('fix.overview.rejected', { n: formatNumber(progress.rejected, locale) }) }}
          </li>
          <li v-if="progress.exported > 0">
            <AppIcon name="download" small />{{
              t('fix.overview.exported', { n: formatNumber(progress.exported, locale) })
            }}
          </li>
        </ul>
      </div>

      <div class="row wrap links">
        <RouterLink :to="{ name: 'fix-listings' }" class="btn btn-small" data-test="all-listings">
          <AppIcon name="list" small />{{ t('fix.overview.allListings') }}
        </RouterLink>
        <RouterLink
          v-if="duplicates > 0"
          :to="{ name: 'fix-duplicates' }"
          class="btn btn-small"
          data-test="duplicates-link"
        >
          <AppIcon name="user" small />{{
            t('fix.queue.duplicatesLink', { n: formatNumber(duplicates, locale) })
          }}
        </RouterLink>
        <RouterLink :to="{ name: 'fix-exports' }" class="btn btn-small" data-test="exports-link">
          <AppIcon name="download" small />{{ t('fix.exports.open') }}
        </RouterLink>
        <RouterLink :to="{ name: 'fix-report' }" class="btn btn-small" data-test="report-link">
          <AppIcon name="chart" small />{{ t('fix.report.open') }}
        </RouterLink>
      </div>
    </section>

    <LiveCard
      v-if="overview && overview.verification.exported > 0"
      :summary="overview.verification"
    />

    <AiReviewCard @finished="refresh" />

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading" class="muted">{{ t('admin.loading') }}</p>

    <div v-if="overview" class="layout">
      <div class="stack">
        <div class="kinds" role="tablist" :aria-label="t('fix.overview.tabsLabel')">
          <button
            v-for="k in kinds"
            :key="k.kind"
            type="button"
            role="tab"
            :aria-selected="tab === k.kind"
            :class="['kind', k.kind, { on: tab === k.kind }]"
            :data-test="`tab-${k.kind}`"
            @click="pick(k.kind)"
          >
            <span class="kind-icon"><AppIcon :name="k.icon" small /></span>
            <span class="kind-text">
              <strong>{{ t(`fix.overview.tabs.${k.kind}`) }}</strong>
              <span class="small muted">{{
                t(
                  'fix.overview.changesLeft',
                  { n: formatNumber(countFor(k.kind), locale) },
                  countFor(k.kind),
                )
              }}</span>
            </span>
          </button>
        </div>

        <div class="row tab-head">
          <h3>{{ t(`fix.overview.tabs.${tab}`) }}</h3>
          <span class="muted small">{{
            t('fix.overview.groups', { n: formatNumber(groupsFor(tab), locale) }, groupsFor(tab))
          }}</span>
        </div>
        <p class="hint tab-hint">{{ t(`fix.queue.kindHint.${tab}`) }}</p>

        <div v-if="lastBulk" class="banner banner-ok" data-test="bulk-done">
          <AppIcon name="check" />
          <span class="spacer">{{
            t('fix.overview.bulkDone', { n: formatNumber(lastBulk.approved, locale) })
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
        <p v-if="bulkError" class="banner banner-bad" role="alert">{{ t(bulkError) }}</p>

        <EmptyState
          v-if="groups.length === 0"
          class="card"
          icon="check"
          :text="
            overview.totals.openChanges === 0
              ? t('fix.overview.allDone')
              : t('fix.overview.emptyTab')
          "
          data-test="empty"
        />
        <IssueGroupCard
          v-for="group in groups"
          :key="`${group.kind}-${group.checkCode}`"
          :group="group"
          :can-bulk="auth.canManageAgency"
          :busy="bulkBusy"
          @approve-all="approveAll(group.checkCode, group.kind, group.bulk.count)"
        />
      </div>

      <FixHistory ref="history" class="history" @changed="load" />
    </div>
  </div>
</template>

<style scoped>
.overview {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.hero {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  margin: 0;
  color: var(--sea);
  font-size: 13px;
  font-weight: 600;
  letter-spacing: 0.04em;
  text-transform: uppercase;
}

.headline {
  margin: 0;
  font-size: clamp(22px, 3.2vw, 30px);
  line-height: 1.2;
}

.sub {
  margin: 0;
}

.stats {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px 20px;
  margin: 4px 0 0;
  padding-block: 14px;
  border-block: 1px solid var(--line);
}

@media (min-width: 720px) {
  .stats {
    grid-template-columns: repeat(4, minmax(0, 1fr));
  }
}

.stats dt {
  color: var(--soft);
  font-size: 14px;
}

.stats dd {
  margin: 2px 0 0;
  font-size: clamp(24px, 3vw, 32px);
  font-weight: 700;
  line-height: 1.1;
}

.stats dd.ok {
  color: var(--ok);
}

.progress {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.progress-head {
  gap: 4px 10px;
  align-items: baseline;
}

.bar {
  display: flex;
  overflow: hidden;
  block-size: 10px;
  border-radius: 999px;
  background: var(--line2);
}

.seg {
  block-size: 100%;
  transition: inline-size 0.3s ease;
}

.approved {
  background: var(--ok);
}

.edited {
  background: var(--sea);
}

.rejected {
  background: var(--slate);
}

.legend {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 16px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.legend li {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}

.dot {
  display: inline-block;
  inline-size: 9px;
  block-size: 9px;
  border-radius: 50%;
}

.links {
  gap: 8px;
}

.layout {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 14px;
  align-items: start;
}

@media (min-width: 1100px) {
  .layout {
    grid-template-columns: minmax(0, 1fr) 300px;
  }

  .history {
    position: sticky;
    inset-block-start: 80px;
  }
}

.kinds {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
}

.kind {
  display: flex;
  align-items: center;
  gap: 10px;
  min-inline-size: 0;
  padding: 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--card);
  color: var(--ink);
  text-align: start;
}

.kind.on {
  border-color: var(--sea);
  background: var(--sea-tint);
  box-shadow: inset 0 0 0 1px var(--sea);
}

.kind-icon {
  display: grid;
  flex: none;
  place-items: center;
  inline-size: 34px;
  block-size: 34px;
  border-radius: var(--radius-sm);
  background: var(--line2);
  color: var(--soft);
}

.kind.on .kind-icon {
  background: var(--sea);
  color: var(--on-sea);
}

.kind-text {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-inline-size: 0;
}

.kind-text strong {
  overflow: hidden;
  font-size: 15px;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/* Phones: the three tabs stack as rows so their names fit. */
@media (max-width: 619px) {
  .kinds {
    grid-template-columns: minmax(0, 1fr);
  }

  .kind {
    padding: 10px 12px;
  }
}

.tab-head {
  gap: 10px;
  align-items: baseline;
  margin-block-start: 4px;
}

.tab-head h3 {
  margin: 0;
  font-size: 18px;
}

.tab-hint {
  margin: -8px 0 0;
}
</style>
