<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { bulkApprove, getOverview, undoBulk, type FixOverview, type IssueGroup } from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import { reviewTab, severityOrder } from '@/core/listings/findings'
import { confidenceFilters, reviewCategories, reviewCategoryFor, reviewSelection, type ReviewCategory, type ReviewConfidence } from './reviewCategories'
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
 * Review by business impact first; certainty is a separate filter. Existing check groups, decisions and routes remain
 * unchanged. Each group shows evidence from one listing and opens its existing review workflow.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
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

/** Most consequential groups first within each business category. */
const sorted = computed(() =>
  [...(overview.value?.groups ?? [])].sort(
    (a, b) => severityOrder[a.severity] - severityOrder[b.severity] || b.count - a.count,
  ),
)
const categories = computed(() =>
  reviewCategories.map(({ id, icon }) => {
    const groups = sorted.value.filter((group) => reviewCategoryFor(group) === id)
    return { id, icon, groups, count: groups.reduce((sum, group) => sum + group.count, 0) }
  }),
)
const selection = computed(() => reviewSelection(route.query))
const category = computed<ReviewCategory>(
  () => selection.value.category ?? categories.value.find((item) => item.count > 0)?.id ?? 'accuracy',
)
const confidence = computed<ReviewConfidence>(() => selection.value.confidence ?? 'all')
const categoryGroups = computed(
  () => categories.value.find((item) => item.id === category.value)?.groups ?? [],
)
const tabOf = (group: IssueGroup) =>
  reviewTab({ kind: group.kind, suggestedValue: group.example.suggestedValue })
const shown = computed(() =>
  categoryGroups.value.filter((group) => confidence.value === 'all' || tabOf(group) === confidence.value),
)
const remaining = (filter: ReviewConfidence) =>
  categoryGroups.value.reduce((sum, group) => sum + (filter === 'all' || tabOf(group) === filter ? group.count : 0), 0)
const returnQuery = computed(() => ({ category: category.value, confidence: confidence.value }))

function selectCategory(value: ReviewCategory) {
  void router.replace({ name: 'fix-queue', query: { category: value } })
}
function selectConfidence(value: ReviewConfidence) {
  void router.replace({ name: 'fix-queue', query: { category: category.value, confidence: value } })
}

/** Groups put aside for now, for this visit only: nothing is decided or changed by skipping. */
const skipped = ref<string[]>([])
const groupKey = (g: IssueGroup) => `${g.kind}-${g.checkCode}`
const open = computed(() => shown.value.filter((g) => !skipped.value.includes(groupKey(g))))
const put = computed(() => shown.value.filter((g) => skipped.value.includes(groupKey(g))))
const skip = (g: IssueGroup) => (skipped.value = [...skipped.value, groupKey(g)])
const unskip = (g: IssueGroup) => (skipped.value = skipped.value.filter((k) => k !== groupKey(g)))

/** Bulk remains opt-in by server policy, within this category and excluding groups put aside for now. */
const approvable = computed(() =>
  categoryGroups.value.filter((g) =>
    tabOf(g) === 'sure' && g.bulk.unlocked && g.bulk.count > 0 && !skipped.value.includes(groupKey(g)),
  ),
)
const approvableCount = computed(() => approvable.value.reduce((sum, g) => sum + g.bulk.count, 0))
const confirming = ref(false)
watch([category, confidence], () => (confirming.value = false))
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
        <div class="categories" role="group" :aria-label="t('fix.categories.label')" data-test="categories">
          <button
            v-for="item in categories"
            :key="item.id"
            type="button"
            class="category"
            :aria-pressed="category === item.id"
            :disabled="bulkBusy"
            :data-test="`category-${item.id}`"
            @click="selectCategory(item.id)"
          >
            <AppIcon :name="item.icon" small />
            <span class="category-name">{{ t(`fix.categories.${item.id}`) }}</span>
            <bdi class="num category-count">{{ formatNumber(item.count, locale) }}</bdi>
          </button>
        </div>

        <div class="row category-head">
          <h3>{{ t(`fix.categories.${category}`) }}</h3>
          <InfoTip :text="t(`fix.categories.${category}About`)" />
          <span class="spacer"></span>
          <span class="muted small">{{
            t('fix.overview.groups', { n: formatNumber(shown.length, locale) }, shown.length)
          }}</span>
        </div>

        <div class="row wrap filter-head">
          <div class="tabs" role="tablist" :aria-label="t('fix.categories.confidence')" data-test="tabs">
            <button
              v-for="filter in confidenceFilters"
              :key="filter"
              type="button"
              role="tab"
              class="tab"
              :aria-selected="confidence === filter"
              :disabled="bulkBusy"
              :data-test="`tab-${filter}`"
              @click="selectConfidence(filter)"
            >
              {{ t(`fix.tabs.${filter}`) }} <bdi>{{ formatNumber(remaining(filter), locale) }}</bdi>
            </button>
          </div>
          <InfoTip
            v-if="confidence !== 'all'"
            :text="t(`fix.tabs.${confidence}About`)"
            data-test="tab-about"
          />
          <span class="spacer"></span>
          <button
            v-if="(confidence === 'all' || confidence === 'sure') && auth.canReview && approvableCount > 0 && !confirming"
            type="button"
            class="btn btn-primary"
            :disabled="bulkBusy"
            data-test="approve-all-sure"
            @click="confirming = true"
          >
            <AppIcon name="check" small />{{ t('fix.categories.approveSure') }}
          </button>
        </div>

        <div v-if="confirming" class="confirm" role="group" data-test="confirm">
          <p class="small">
            {{
              t('fix.categories.confirmSure', {
                category: t(`fix.categories.${category}`),
                n: formatNumber(approvableCount, locale),
                groups: formatNumber(approvable.length, locale),
              })
            }}
          </p>
          <div class="row wrap actions">
            <button
              type="button"
              class="btn btn-primary"
              :disabled="bulkBusy"
              data-test="confirm-yes"
              @click="approveAllSure"
            >
              <AppIcon name="check" small />{{
                t('fix.overview.confirmYes', { n: formatNumber(approvableCount, locale) })
              }}
            </button>
            <button type="button" class="btn" @click="confirming = false">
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
            class="btn"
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
            overview.totals.openChanges === 0 ? t('fix.overview.allDone') : t('fix.categories.empty')
          "
          data-test="empty"
        />
        <IssueGroupCard
          v-for="group in open"
          :key="groupKey(group)"
          :group="group"
          :return-query="returnQuery"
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
            :return-query="returnQuery"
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

.categories {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 190px), 1fr));
  gap: 8px;
}

.category {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: center;
  gap: 8px;
  min-block-size: 58px;
  padding: 10px 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--card);
  color: var(--ink);
  text-align: start;
  font-weight: 600;
}

.category[aria-pressed='true'] {
  border-color: var(--sea);
  background: var(--sea-tint);
  color: var(--sea);
}

.category-count {
  font-variant-numeric: tabular-nums;
}

.category-name {
  overflow-wrap: anywhere;
}

.category-head,
.filter-head {
  gap: 8px;
  align-items: center;
}

.category-head h3 {
  margin: 0;
  font-size: 18px;
}

@media (max-width: 520px) {
  .categories {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .category {
    grid-template-columns: auto minmax(0, 1fr);
  }

  .category-name {
    font-size: 13px;
  }

  .category-count {
    grid-column: 2;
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
