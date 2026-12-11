<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { bulkApprove, getOverview, undoBulk, type FixOverview, type IssueGroup } from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import { reviewTab, type ReviewTab } from '@/core/listings/findings'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatNumber } from '@/core/format'
import { useFixCountsStore } from '@/core/stores/fixCounts'
import { useAuthStore } from '@/core/stores/auth'
import IssueGroupCard from './IssueGroupCard.vue'
import FixSummary from './FixSummary.vue'
import FixHistory from './FixHistory.vue'

/**
 * Fix review: the open findings in three tabs by how sure BaytReel is: sure fixes (apply), likely fixes (look, then
 * apply) and needs checking (a person decides). Each group shows one real before and after and opens a one-by-one
 * review. How the cleanup is going is at the top and the team's recent decisions at the bottom; the files for the agency are on Exports.
 */
const { t, locale } = useI18n()
const auth = useAuthStore()
const fixCounts = useFixCountsStore()

const overview = ref<FixOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const history = ref<InstanceType<typeof FixHistory> | null>(null)

async function load() {
  errorKey.value = null
  try {
    overview.value = await getOverview()
    fixCounts.set(overview.value)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(() => void load())

const severityRank = { serious: 0, missing: 1, polish: 2 } as const
const tabs: ReviewTab[] = ['sure', 'likely', 'check']

/** Worst first, then the biggest groups. */
const sorted = computed(() =>
  [...(overview.value?.groups ?? [])].sort(
    (a, b) => severityRank[a.severity] - severityRank[b.severity] || b.count - a.count,
  ),
)
const tabOf = (g: IssueGroup) =>
  reviewTab({ kind: g.kind, suggestedValue: g.example.suggestedValue })
const byTab = computed(() => ({
  sure: sorted.value.filter((g) => tabOf(g) === 'sure'),
  likely: sorted.value.filter((g) => tabOf(g) === 'likely'),
  check: sorted.value.filter((g) => tabOf(g) === 'check'),
}))
const remaining = (tab: ReviewTab) => byTab.value[tab].reduce((sum, g) => sum + g.count, 0)

const chosen = ref<ReviewTab | null>(null)
/** The tab the reviewer picked, else the first one with work left. */
const tab = computed<ReviewTab>(
  () => chosen.value ?? tabs.find((name) => byTab.value[name].length > 0) ?? 'sure',
)
const shown = computed(() => byTab.value[tab.value])

/** Groups put aside for now, for this visit only: nothing is decided or changed by skipping. */
const skipped = ref<string[]>([])
const groupKey = (g: IssueGroup) => `${g.kind}-${g.checkCode}`
const open = computed(() => shown.value.filter((g) => !skipped.value.includes(groupKey(g))))
const put = computed(() => shown.value.filter((g) => skipped.value.includes(groupKey(g))))
const skip = (g: IssueGroup) => (skipped.value = [...skipped.value, groupKey(g)])
const unskip = (g: IssueGroup) => (skipped.value = skipped.value.filter((k) => k !== groupKey(g)))

/** The sure fixes bulk approval allows: every group of proven fixes, never a group that needs a person. */
const approvable = computed(() =>
  byTab.value.sure.filter((g) => g.bulk.unlocked && g.bulk.count > 0),
)
const approvableCount = computed(() => approvable.value.reduce((sum, g) => sum + g.bulk.count, 0))
const confirming = ref(false)
const lastBatches = ref<{ batchId: string; approved: number }[]>([])
const lastApproved = computed(() => lastBatches.value.reduce((sum, b) => sum + b.approved, 0))
const bulkError = ref<string | null>(null)
const bulkBusy = ref(false)

async function approveAllSure() {
  confirming.value = false
  bulkBusy.value = true
  bulkError.value = null
  const done: { batchId: string; approved: number }[] = []
  try {
    for (const g of approvable.value) {
      done.push(await bulkApprove(g.checkCode, g.bulk.count, g.kind))
    }
  } catch (error) {
    bulkError.value = errorMessageKey(error)
  } finally {
    lastBatches.value = done
    bulkBusy.value = false
  }
  await refresh()
}

async function undoLastBulk() {
  if (lastBatches.value.length === 0) return
  bulkBusy.value = true
  try {
    for (const b of lastBatches.value) await undoBulk(b.batchId)
    lastBatches.value = []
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
    <FixSummary :overview="overview" />

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading" class="muted">{{ t('admin.loading') }}</p>

    <div v-if="overview" class="layout">
      <div class="stack">
        <div class="tabs" role="tablist" data-test="tabs">
          <button
            v-for="(name, i) in tabs"
            :key="name"
            type="button"
            role="tab"
            :aria-selected="tab === name"
            :class="['tab', { active: tab === name }]"
            :data-test="`tab-${name}`"
            @click="chosen = name"
          >
            <AppIcon :name="name === 'sure' ? 'check' : name === 'likely' ? 'sparkle' : 'search'" />
            <span class="tab-text">
              <strong>{{ i + 1 }}. {{ t(`fix.tabs.${name}`) }}</strong>
              <span class="muted small">{{
                t(
                  'fix.tabs.remaining',
                  { n: formatNumber(remaining(name), locale) },
                  remaining(name),
                )
              }}</span>
            </span>
          </button>
        </div>

        <div class="row tab-head">
          <h3>{{ t(`fix.tabs.${tab}`) }}</h3>
          <InfoTip :text="t(`fix.tabs.${tab}About`)" data-test="tab-about" />
          <span class="muted small">{{
            t('fix.overview.groups', { n: formatNumber(shown.length, locale) }, shown.length)
          }}</span>
          <span class="spacer"></span>
          <button
            v-if="tab === 'sure' && auth.canReview && approvableCount > 0 && !confirming"
            type="button"
            class="btn btn-small"
            :disabled="bulkBusy"
            data-test="approve-all-sure"
            @click="confirming = true"
          >
            <AppIcon name="check" small />{{ t('fix.overview.approveAllSure') }}
          </button>
        </div>

        <div v-if="confirming" class="confirm" role="group" data-test="confirm">
          <p class="small">
            {{
              t('fix.overview.confirmSure', {
                n: formatNumber(approvableCount, locale),
                groups: formatNumber(approvable.length, locale),
              })
            }}
          </p>
          <div class="row wrap actions">
            <button
              type="button"
              class="btn btn-small btn-ok"
              :disabled="bulkBusy"
              data-test="confirm-yes"
              @click="approveAllSure"
            >
              <AppIcon name="check" small />{{
                t('fix.overview.confirmYes', { n: formatNumber(approvableCount, locale) })
              }}
            </button>
            <button type="button" class="btn btn-small btn-ghost" @click="confirming = false">
              {{ t('admin.cancel') }}
            </button>
          </div>
        </div>

        <div v-if="lastBatches.length > 0" class="banner banner-ok" data-test="bulk-done">
          <AppIcon name="check" />
          <span class="spacer">{{
            t('fix.overview.bulkDone', { n: formatNumber(lastApproved, locale) })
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
          v-if="shown.length === 0"
          class="card"
          icon="check"
          :text="
            overview.totals.openChanges === 0 ? t('fix.overview.allDone') : t('fix.tabs.empty')
          "
          data-test="empty"
        />
        <IssueGroupCard
          v-for="group in open"
          :key="groupKey(group)"
          :group="group"
          @skip="skip(group)"
        />
        <template v-if="put.length > 0">
          <h4 class="muted small skipped-head">
            {{ t('fix.overview.skipped', { n: formatNumber(put.length, locale) }, put.length) }}
          </h4>
          <IssueGroupCard
            v-for="group in put"
            :key="groupKey(group)"
            :group="group"
            skipped
            @unskip="unskip(group)"
          />
        </template>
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

.tab-head {
  gap: 10px;
  align-items: baseline;
  margin-block-start: 4px;
}

.tab-head h3 {
  margin: 0;
  font-size: 18px;
}

.tabs {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
}

.tab {
  display: flex;
  gap: 10px;
  align-items: center;
  padding: 10px 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--card);
  color: inherit;
  font: inherit;
  text-align: start;
  cursor: pointer;
}

.tab.active {
  border-color: var(--sea);
  background: var(--sea-tint);
}

.tab-text {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
}

@media (max-width: 719px) {
  .tabs {
    grid-template-columns: 1fr;
  }
}

.skipped-head {
  margin: 4px 0 0;
}

.confirm {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 12px;
  border-inline-start: 4px solid var(--ok);
  border-radius: var(--radius-sm);
  background: var(--ok-tint);
}

.confirm p {
  margin: 0;
}

.actions {
  gap: 6px;
}
</style>
