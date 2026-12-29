<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { bulkApprove, getOverview, undoBulk, type BulkMode, type DuplicateGroup, type GroupBulk, type IssueGroup, type Proposal } from '@/api/fix'
import {
  getListing,
  getOpenFindings,
  type Finding,
  type FindingKind,
  type ListingDetail,
} from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatNumber, formatUsd } from '@/core/format'
import { reviewTab, severityOrder } from '@/core/listings/findings'
import { useAuthStore } from '@/core/stores/auth'
import FindingCard from './FindingCard.vue'
import FixDuplicatesView from './FixDuplicatesView.vue'
import { groupsForReviewTopic, reviewGroupKey, reviewSelection, reviewTopics } from './reviewCategories'

/**
 * One issue group, one finding at a time ("Review listing 3 of 310"): the listing it is on beside the change and its
 * buttons (below it on phones). Deciding moves to the next one; previous and next step through without deciding;
 * Pause goes back to the review home. Where bulk approval allows, "Approve remaining" takes the rest of the group.
 * Decisions are the same as on the listing review.
 */
const route = useRoute()
const backToReview = computed(() => ({ name: 'fix-queue', query: reviewSelection(route.query) }))
const { t, te, locale } = useI18n()
const auth = useAuthStore()

const kind = computed(() => route.params.kind as FindingKind)
const code = computed(() => route.params.code as string)
const isTopic = computed(() => route.params.kind === 'topic')
const topicDefinition = computed(() => reviewTopics.find(({ id }) => id === code.value))
const topicCategory = computed(() => isTopic.value ? reviewSelection(route.query).category : undefined)
const topicName = computed(() => {
  if (topicDefinition.value) return t(`fix.topics.${topicDefinition.value.id}`)
  const check = code.value.replace(/^check-/, '')
  return te(`fix.checks.${check}`) ? t(`fix.checks.${check}`) : check.replace(/_/g, ' ')
})
const topicGroups = ref<IssueGroup[]>([])
let topicCursor = 0
let session = 0
let pendingMore: Promise<void> | null = null
const selectedGroupKeys = computed(() => typeof route.query.groups === 'string' ? route.query.groups.split(',') : null)
const topicGroupQuery = computed(() => isTopic.value ? route.query.groups : undefined)

const findings = ref<Finding[]>([])
const total = ref(0)
const index = ref(0)
const decided = ref<Record<string, Proposal>>({})
const comparisons = ref<Record<string, DuplicateGroup>>({})
const listings = ref<Record<string, ListingDetail>>({})
const loading = ref(true)
const paging = ref(false)
const exhausted = ref(false)
const errorKey = ref<string | null>(null)

const current = computed(() => findings.value[index.value] ?? null)
const comparisonKey = (finding: Finding): string | null =>
  isTopic.value && finding.checkCode === 'near_duplicate' ? finding.params.group || null : null
const currentIsComparison = computed(() => isTopic.value && current.value?.checkCode === 'near_duplicate')
const currentComparisonKey = computed(() => current.value ? comparisonKey(current.value) : null)
const currentScope = computed(() => current.value ? reviewGroupKey(current.value) : null)
const checkName = computed(() => {
  const check = current.value?.checkCode ?? code.value
  if (isTopic.value && !current.value) return topicName.value
  return te(`fix.checks.${check}`) ? t(`fix.checks.${check}`) : check.replace(/_/g, ' ')
})
const listing = computed(() =>
  current.value ? listings.value[current.value.listingId] : undefined,
)
// A comparison may include a previously closed member; never count more comparison
// findings than the open near-duplicate stream contained when this topic was loaded.
const comparisonTotal = computed(() => topicGroups.value
  .filter((group) => group.checkCode === 'near_duplicate')
  .reduce((sum, group) => sum + group.count, 0),
)
const comparisonCount = computed(() => Math.min(
  comparisonTotal.value,
  Object.values(comparisons.value).reduce((sum, group) => sum + (group.reviewedCount ?? group.listings.length), 0),
))
const comparisonApproved = computed(() => Math.min(
  comparisonCount.value,
  Object.values(comparisons.value).reduce((sum, group) =>
    sum + (group.approvedCount ?? (group.status === 'kept' ? group.listings.length - 1 : 0)), 0),
))
const decidedCount = computed(() => Object.keys(decided.value).length + comparisonCount.value)
const left = computed(() => Math.max(0, total.value - decidedCount.value))
const done = computed(
  () => !loading.value && ((total.value > 0 && left.value === 0) || bulkDone.value !== null)
    // Keep the last side-by-side result on screen so it can still be undone.
    && !(currentComparisonKey.value && comparisons.value[currentComparisonKey.value])
    && (!isTopic.value || code.value !== 'duplicates' || (
      exhausted.value && findings.value.every((finding) => {
        const key = comparisonKey(finding)
        return !!decided.value[finding.id] || !!(key && comparisons.value[key])
      })
    )),
)

/**
 * Loads open findings not seen yet. Decided ones leave the open list, so the first page usually
 * holds the next ones; pages after it are read only when skipped findings fill it.
 */
function more(): Promise<void> {
  if (pendingMore) return pendingMore
  const generation = session
  paging.value = true
  pendingMore = loadMore().finally(() => {
    if (generation === session) {
      pendingMore = null
      paging.value = false
    }
  })
  return pendingMore
}

async function loadMore() {
  if (exhausted.value) return
  const generation = session
  const seen = new Set(findings.value.map((f) => f.id))
  const compared = new Set(findings.value.map(comparisonKey).filter((key): key is string => key !== null))
  const topic = isTopic.value
  // Within a topic, consume each original check/kind stream before moving to the next.
  // The original API and per-finding decision policy stay intact.
  while (!topic || topicCursor < topicGroups.value.length) {
    const group = topic ? topicGroups.value[topicCursor]! : { checkCode: code.value, kind: kind.value }
    for (let page = 1; ; page++) {
      const result = await getOpenFindings(group.checkCode, group.kind, page)
      if (generation !== session) return
      if (!topic && page === 1 && findings.value.length === 0) total.value = result.total
      const fresh = result.items.filter((f) => {
        if (seen.has(f.id)) return false
        const key = comparisonKey(f)
        if (key && compared.has(key)) return false
        seen.add(f.id)
        if (key) compared.add(key)
        return true
      })
      if (fresh.length > 0) {
        findings.value.push(...fresh)
        return
      }
      if (page * result.pageSize >= result.total) break
    }
    if (!topic) break
    topicCursor++
  }
  exhausted.value = true
}

async function start(preserveTopicBatch = false) {
  const generation = ++session
  pendingMore = null
  paging.value = false
  loading.value = true
  errorKey.value = null
  findings.value = []
  total.value = 0
  decided.value = {}
  comparisons.value = {}
  index.value = 0
  exhausted.value = false
  topicGroups.value = []
  topicCursor = 0
  bulkMode.value = 'never'
  bulk.value = null
  bulkTarget.value = null
  bulkOpen.value = false
  bulkDone.value = null
  bulkError.value = null
  if (!preserveTopicBatch) lastTopicBatch.value = null
  const groupCode = code.value
  const groupKind = kind.value
  try {
    if (isTopic.value) {
      const selected = selectedGroupKeys.value
      const overview = await getOverview()
      if (generation !== session) return
      // A selected set of check/kind keys also preserves any groups skipped in the overview.
      const matching = groupsForReviewTopic(overview.groups, groupCode, topicCategory.value, selected)
      topicGroups.value = selected ? matching : matching.sort(
        (a, b) => severityOrder[a.severity] - severityOrder[b.severity] || b.count - a.count,
      )
      total.value = topicGroups.value.reduce((sum, group) => sum + group.count, 0)
    } else {
      // Fail closed if the overview is unavailable; individual review remains available.
      void getOverview()
        .then((overview) => {
          if (generation === session) {
            const policy = overview.groups.find((g) => g.checkCode === groupCode && g.kind === groupKind)?.bulk
            bulkMode.value = policy && policy.count > 0 ? policy.mode : 'never'
          }
        })
        .catch(() => {})
    }
    await more()
  } catch (error) {
    if (generation === session) errorKey.value = errorMessageKey(error)
  } finally {
    if (generation === session) loading.value = false
  }
}

onMounted(() => void start())
watch([kind, code, topicGroupQuery, topicCategory], () => void start())

// The listing behind the current finding, fetched once.
watch(
  current,
  async (finding) => {
    if (!finding || (isTopic.value && finding.checkCode === 'near_duplicate') || listings.value[finding.listingId]) return
    try {
      listings.value[finding.listingId] = await getListing(finding.listingId)
    } catch {
      // The finding still shows; only the listing beside it is missing.
    }
  },
  { immediate: true },
)

async function go(step: number) {
  if (bulkBusy.value || paging.value) return
  const generation = session
  const next = index.value + step
  if (next < 0) return
  if (next >= findings.value.length) {
    try {
      await more()
    } catch (error) {
      errorKey.value = errorMessageKey(error)
      return
    }
    if (generation !== session || next >= findings.value.length) return
  }
  index.value = next
}

/** After a decision, the next undecided item; never move someone who already navigated away. */
function advanceLater() {
  const generation = session
  const from = index.value
  const original = findings.value[from]
  const stillDecided = () => {
    if (!original) return false
    const key = comparisonKey(original)
    return !!decided.value[original.id] || !!(key && comparisons.value[key])
  }
  setTimeout(async () => {
    try {
      for (let i = from + 1; generation === session && index.value === from && stillDecided() && !bulkBusy.value && !bulkOpen.value; i++) {
        if (i >= findings.value.length) await more()
        if (generation !== session || index.value !== from || !stillDecided() || i >= findings.value.length) return
        const finding = findings.value[i]!
        const key = comparisonKey(finding)
        if (!decided.value[finding.id] && !(key && comparisons.value[key])) {
          index.value = i
          return
        }
      }
    } catch (error) {
      if (generation === session) errorKey.value = errorMessageKey(error)
    }
  }, 500)
}

function onDecided(proposal: Proposal) {
  decided.value = { ...decided.value, [proposal.findingId]: proposal }
  advanceLater()
}

function onCompared(group: DuplicateGroup) {
  if (group.status === 'open') return
  comparisons.value = { ...comparisons.value, [group.key]: group }
  advanceLater()
}

function onComparisonUndone(group: DuplicateGroup) {
  const next = { ...comparisons.value }
  delete next[group.key]
  comparisons.value = next
}

function onUndone(findingId: string) {
  const next = { ...decided.value }
  delete next[findingId]
  decided.value = next
}

const approvedCount = computed(
  () => Object.values(decided.value).filter((p) => p.status !== 'rejected').length + comparisonApproved.value,
)
const keptCount = computed(() => decidedCount.value - approvedCount.value)

/** What bulk approval allows for this group right now; read when the reviewer asks, so the count is current. */
const bulkMode = ref<BulkMode>('never')
const bulk = ref<GroupBulk | null>(null)
const bulkTarget = ref<{ checkCode: string; kind: FindingKind } | null>(null)
const bulkOpen = ref(false)
const bulkBusy = ref(false)
const bulkDone = ref<number | null>(null)
const bulkError = ref<string | null>(null)
const lastTopicBatch = ref<{ batchId: string; approved: number } | null>(null)
const currentTopicPolicy = computed(() =>
  topicGroups.value.find((g) => reviewGroupKey(g) === currentScope.value)?.bulk,
)
const canBulk = computed(
  () =>
    auth.canReview &&
    !currentIsComparison.value &&
    (isTopic.value
      ? !!currentTopicPolicy.value && currentTopicPolicy.value.mode !== 'never' && currentTopicPolicy.value.count > 0
      : bulkMode.value !== 'never') &&
    reviewTab(current.value ?? { kind: kind.value, suggestedValue: null }) !== 'check',
)

watch(() => current.value?.id, () => {
  bulkOpen.value = false
  bulkTarget.value = null
  bulk.value = null
  bulkError.value = null
})

async function askBulk() {
  if (bulkBusy.value || paging.value || !canBulk.value || !current.value) return
  const generation = session
  const target = { checkCode: current.value.checkCode, kind: current.value.kind }
  const findingId = current.value.id
  bulkError.value = null
  bulkBusy.value = true
  try {
    const overview = await getOverview()
    if (generation !== session || current.value?.id !== findingId || currentScope.value !== reviewGroupKey(target)) return
    const group = overview.groups.find((g) => reviewGroupKey(g) === reviewGroupKey(target))
    if (isTopic.value) {
      topicGroups.value = topicGroups.value.map((g) => reviewGroupKey(g) === reviewGroupKey(target) && group ? { ...g, bulk: group.bulk } : g)
    } else {
      bulkMode.value = group && group.bulk.count > 0 ? group.bulk.mode : 'never'
    }
    bulk.value = group?.bulk.unlocked && group.bulk.mode !== 'never' && group.bulk.count > 0 ? group.bulk : null
    bulkTarget.value = bulk.value ? target : null
    bulkOpen.value = bulk.value !== null
    if (!bulk.value) bulkError.value = 'fix.group.bulkNotYet'
  } catch (error) {
    if (generation === session) bulkError.value = errorMessageKey(error)
  } finally {
    bulkBusy.value = false
  }
}

async function approveRemaining() {
  const target = bulkTarget.value
  if (bulkBusy.value || !bulk.value || !target || currentScope.value !== reviewGroupKey(target)) return
  const generation = session
  const topic = isTopic.value
  bulkBusy.value = true
  try {
    const result = await bulkApprove(target.checkCode, bulk.value.count, target.kind)
    if (generation !== session) return
    bulkOpen.value = false
    if (topic) {
      // The backend may approve only a subset of the stream. Reload the *open* topic so
      // other checks and any ineligible findings remain reviewable, without stale cards.
      lastTopicBatch.value = result
      await start(true)
    } else {
      bulkDone.value = result.approved
      total.value = decidedCount.value
    }
  } catch (error) {
    if (generation === session) bulkError.value = errorMessageKey(error)
  } finally {
    bulkBusy.value = false
  }
}

async function undoTopicBatch() {
  const batch = lastTopicBatch.value
  if (!batch || bulkBusy.value) return
  const generation = session
  bulkBusy.value = true
  bulkError.value = null
  try {
    await undoBulk(batch.batchId)
    if (generation !== session) return
    lastTopicBatch.value = null
    await start(true)
  } catch (error) {
    if (generation === session) bulkError.value = errorMessageKey(error)
  } finally {
    bulkBusy.value = false
  }
}

const price = computed(() => {
  const l = listing.value
  if (!l?.priceAmount) return ''
  return l.priceCurrency && l.priceCurrency.toUpperCase() !== 'USD'
    ? `${formatNumber(l.priceAmount, locale.value)} ${l.priceCurrency}`
    : formatUsd(l.priceAmount, locale.value)
})
const siteUrl = computed(() => listing.value?.sources.find((s) => s.url)?.url ?? null)
const photo = computed(() => listing.value?.photoUrls[0] ?? null)
const photoFailed = ref(false)
watch(photo, () => (photoFailed.value = false))
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <div class="group-review">
    <div class="dialog card">
      <header class="head">
        <div class="row">
          <p class="crumb small muted">
            {{ isTopic ? topicName : t('fix.group.crumb') }}
          </p>
          <span class="spacer"></span>
          <RouterLink
            :to="backToReview"
            class="close"
            :aria-label="t('fix.group.back')"
            data-test="close"
          >
            <AppIcon name="close" small />
          </RouterLink>
        </div>
        <div class="head-main">
          <div class="head-position">
            <h2 v-if="total > 0" data-test="position">
              {{ t(isTopic && code === 'duplicates' ? 'fix.topics.duplicatePosition' : isTopic ? 'fix.topics.position' : 'fix.group.position', { n: n(Math.min(index + 1, total)), total: n(total) }) }}
            </h2>
            <h2 v-else>{{ checkName }}</h2>
            <p v-if="total > 0" class="small muted num">
              {{ t('fix.group.approvedCount', { n: n(approvedCount) }) }} ·
              {{ t('fix.group.keptCount', { n: n(keptCount) }) }} ·
              {{ t('fix.group.left', { n: n(left) }) }}
            </p>
          </div>
          <div v-if="!errorKey && !loading && !done && current" class="row nav">
            <button
              type="button"
              class="btn"
              :disabled="bulkBusy || paging || index === 0"
              :aria-label="t('fix.group.previous')"
              data-test="previous"
              @click="go(-1)"
            >
              <AppIcon name="back" small flip />
            </button>
            <button
              type="button"
              class="btn"
              :disabled="bulkBusy || paging || (exhausted && index >= findings.length - 1)"
              :aria-label="t('fix.group.next')"
              data-test="next"
              @click="go(1)"
            >
              <AppIcon name="arrow" small flip />
            </button>
            <RouterLink :to="backToReview" class="btn" data-test="pause">
              {{ t('fix.group.pause') }}
            </RouterLink>
          </div>
        </div>
      </header>

      <div v-if="lastTopicBatch" class="row wrap banner banner-ok" data-test="topic-bulk-done">
        <span class="spacer">{{ t('fix.overview.bulkDone', { n: n(lastTopicBatch.approved) }) }}</span>
        <button v-if="auth.canReview" type="button" class="btn" :disabled="bulkBusy" data-test="topic-bulk-undo" @click="undoTopicBatch">
          {{ t('fix.queue.bulk.undo') }}
        </button>
      </div>
      <p v-if="bulkError" class="small error-text" role="alert">{{ t(bulkError) }}</p>
      <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
      <p v-else-if="loading" class="muted pad">{{ t('admin.loading') }}</p>
      <EmptyState
        v-else-if="done || !current"
        icon="check"
        :text="
          bulkDone !== null
            ? t('fix.group.bulkDone', { n: n(bulkDone) })
            : done
              ? t('fix.group.done')
              : t('fix.group.empty')
        "
        data-test="group-done"
      >
        <RouterLink :to="backToReview" class="btn">{{
          t('fix.group.back')
        }}</RouterLink>
      </EmptyState>

      <template v-else>
        <FixDuplicatesView
          v-if="currentComparisonKey"
          :key="currentComparisonKey"
          :embedded-group-key="currentComparisonKey"
          class="comparison"
          @decided="onCompared"
          @undone="onComparisonUndone"
        />
        <p v-else-if="currentIsComparison" class="banner banner-bad" role="alert">{{ t('fix.topics.comparisonUnavailable') }}</p>
        <div v-else class="pair">
          <section class="listing" data-test="listing">
            <div class="photo">
              <img
                v-if="photo && !photoFailed"
                :src="photo"
                alt=""
                referrerpolicy="no-referrer"
                @error="photoFailed = true"
              />
              <span v-else class="no-photo muted small"
                ><AppIcon name="image" />{{ t('fix.group.noPhoto') }}</span
              >
            </div>
            <div class="stack info">
              <span v-if="current.listingRef" class="small muted ref"
                >{{ t('fix.group.sourceListing') }} ·
                <bdi class="ltr">{{ current.listingRef }}</bdi></span
              >
              <strong class="title"
                ><bdi>{{ current.listingTitle || t('listings.untitled') }}</bdi></strong
              >
              <span v-if="listing" class="small muted">
                <bdi v-if="listing.location">{{ listing.location }}</bdi>
                <template v-if="price">
                  · <bdi class="ltr">{{ price }}</bdi></template
                >
              </span>
              <details
                v-if="listing?.description"
                :key="current.id"
                class="source-description"
                data-test="source-description"
              >
                <summary>{{ t('listings.description') }}</summary>
                <p dir="auto">{{ listing.description }}</p>
              </details>
              <a
                v-if="siteUrl"
                :href="siteUrl"
                class="btn"
                target="_blank"
                rel="noopener noreferrer"
                data-test="view-on-site"
                ><AppIcon name="link" small />{{ t('listings.viewOnWebsite') }}</a
              >
              <span v-else-if="listing" class="muted small" data-test="no-site-url">{{
                t('listings.noWebsiteUrl')
              }}</span>
            </div>
          </section>

          <section class="decide stack">
            <FindingCard
              :key="current.id"
              :finding="current"
              :proposal="decided[current.id] ?? null"
              :can-decide="auth.canReview && !bulkBusy && !bulkOpen"
              :title="checkName"
              @decided="onDecided"
              @undone="onUndone"
            />
            <p v-if="!auth.canReview" class="status-note">{{ t('fix.review.readOnly') }}</p>
          </section>
        </div>

        <footer v-if="canBulk" class="foot">
          <div class="bulk">
            <button
              v-if="!bulkOpen"
              type="button"
              class="btn btn-primary"
              data-test="approve-remaining"
              :disabled="bulkBusy || paging"
              @click="askBulk"
            >
              {{ isTopic ? t('fix.topics.approveCurrentCheck', { check: checkName }) : t('fix.group.approveRemaining') }}<AppIcon name="arrow" small flip />
            </button>
            <div v-else class="row wrap confirm" data-test="confirm">
              <span class="small">{{
                isTopic ? t('fix.topics.confirmCurrentCheck', { n: n(bulk?.count ?? 0), check: checkName }, bulk?.count ?? 0) : t('fix.group.confirmRemaining', { n: n(bulk?.count ?? 0) })
              }}</span>
              <button
                type="button"
                class="btn btn-primary"
                :disabled="bulkBusy"
                data-test="confirm-yes"
                @click="approveRemaining"
              >
                {{ t('fix.group.confirmYes', { n: n(bulk?.count ?? 0) }) }}
              </button>
              <button type="button" class="btn" @click="bulkOpen = false">
                {{ t('admin.cancel') }}
              </button>
            </div>
          </div>
        </footer>
      </template>
    </div>
  </div>
</template>

<style scoped>
.group-review {
  display: flex;
  justify-content: center;
}

.dialog {
  inline-size: min(100%, 920px);
  padding: 0;
  overflow: hidden;
}

.head {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 14px 18px;
  border-block-end: 1px solid var(--line);
}

.head-main {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px 16px;
}

.head-position {
  min-inline-size: 0;
  flex: 1 1 280px;
  overflow-wrap: anywhere;
}

.head h2 {
  margin: 0;
  font-size: 20px;
}

.head p {
  margin: 0;
}

.crumb {
  text-transform: uppercase;
  letter-spacing: 0.04em;
}

.close {
  display: grid;
  place-items: center;
  inline-size: 32px;
  block-size: 32px;
  border-radius: 999px;
  color: var(--soft);
}

.pad {
  padding: 18px;
}

.comparison {
  padding: 12px;
}

.pair {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
}

/* Desktop: the listing on the start side, the change beside it. Phones: the listing first, then the change. */
@media (min-width: 760px) {
  .pair {
    grid-template-columns: minmax(0, 2fr) minmax(0, 3fr);
  }

  .listing {
    border-inline-end: 1px solid var(--line);
  }
}

.decide {
  align-content: start;
  gap: 10px;
  padding: 16px 18px;
}

.listing {
  display: flex;
  flex-direction: column;
  gap: 12px;
  padding-block-end: 14px;
}

.photo {
  display: grid;
  place-items: center;
  aspect-ratio: 4 / 3;
  background: var(--line2);
}

.photo img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.no-photo {
  display: inline-flex;
  gap: 6px;
  align-items: center;
}

.info {
  gap: 6px;
  padding: 0 18px;
}

.source-description {
  font-size: 13px;
  overflow-wrap: anywhere;
}

.source-description summary {
  cursor: pointer;
  font-weight: 600;
}

.source-description p {
  white-space: pre-wrap;
  margin-block: 8px;
  max-block-size: 280px;
  overflow-y: auto;
}

.info .btn {
  align-self: flex-start;
}

.ref {
  font-weight: 600;
  text-transform: uppercase;
}

.title {
  font-size: 16px;
  overflow-wrap: anywhere;
}

.foot {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px 18px;
  border-block-start: 1px solid var(--line);
  background: var(--bg);
}

.nav {
  flex: none;
  flex-wrap: wrap;
  gap: 8px;
  margin-inline-start: auto;
}

.bulk {
  display: flex;
  flex-direction: column;
  gap: 6px;
  align-items: center;
}

.confirm {
  gap: 8px;
  align-items: center;
  justify-content: center;
}

.btn .arrow {
  margin-inline-start: 4px;
}

@media (max-width: 759px) {
  .photo {
    aspect-ratio: 16 / 9;
  }
}
</style>
