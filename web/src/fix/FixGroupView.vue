<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import type { Proposal } from '@/api/fix'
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
import FindingTags from '@/core/listings/FindingTags.vue'
import { findingAction } from '@/core/listings/findings'
import { useAuthStore } from '@/core/stores/auth'
import FindingCard from './FindingCard.vue'

/**
 * One issue group, one finding at a time (the prototype's "review one by one"): the change and its
 * buttons first, the listing it is on beside it (below on phones). Deciding moves to the next one;
 * previous and next step through without deciding. Decisions are the same as on the listing review.
 */
const route = useRoute()
const { t, te, locale } = useI18n()
const auth = useAuthStore()

const kind = computed(() => route.params.kind as FindingKind)
const code = computed(() => route.params.code as string)

const findings = ref<Finding[]>([])
const total = ref(0)
const index = ref(0)
const decided = ref<Record<string, Proposal>>({})
const listings = ref<Record<string, ListingDetail>>({})
const loading = ref(true)
const exhausted = ref(false)
const errorKey = ref<string | null>(null)

const checkName = computed(() =>
  te(`fix.checks.${code.value}`) ? t(`fix.checks.${code.value}`) : code.value.replace(/_/g, ' '),
)
const current = computed(() => findings.value[index.value] ?? null)
const listing = computed(() =>
  current.value ? listings.value[current.value.listingId] : undefined,
)
const decidedCount = computed(() => Object.keys(decided.value).length)
const left = computed(() => Math.max(0, total.value - decidedCount.value))
const done = computed(() => !loading.value && total.value > 0 && left.value === 0)

/**
 * Loads open findings not seen yet. Decided ones leave the open list, so the first page usually
 * holds the next ones; pages after it are read only when skipped findings fill it.
 */
async function more() {
  if (exhausted.value) return
  const seen = new Set(findings.value.map((f) => f.id))
  for (let page = 1; ; page++) {
    const result = await getOpenFindings(code.value, kind.value, page)
    if (page === 1 && findings.value.length === 0) total.value = result.total
    const fresh = result.items.filter((f) => !seen.has(f.id))
    if (fresh.length > 0) {
      findings.value.push(...fresh)
      return
    }
    if (page * result.pageSize >= result.total) {
      exhausted.value = true
      return
    }
  }
}

async function start() {
  loading.value = true
  errorKey.value = null
  findings.value = []
  decided.value = {}
  index.value = 0
  exhausted.value = false
  try {
    await more()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(start)
watch([kind, code], start)

// The listing behind the current finding, fetched once.
watch(
  current,
  async (finding) => {
    if (!finding || listings.value[finding.listingId]) return
    try {
      listings.value[finding.listingId] = await getListing(finding.listingId)
    } catch {
      // The finding still shows; only the listing beside it is missing.
    }
  },
  { immediate: true },
)

async function go(step: number) {
  const next = index.value + step
  if (next < 0) return
  if (next >= findings.value.length) {
    await more()
    if (next >= findings.value.length) return
  }
  index.value = next
}

/** After a decision, the next undecided one, a moment later so the reviewer sees it was saved. */
function onDecided(proposal: Proposal) {
  decided.value = { ...decided.value, [proposal.findingId]: proposal }
  setTimeout(async () => {
    for (let i = index.value + 1; ; i++) {
      if (i >= findings.value.length) await more()
      if (i >= findings.value.length) return
      if (!decided.value[findings.value[i]!.id]) {
        index.value = i
        return
      }
    }
  }, 500)
}

function onUndone(findingId: string) {
  const next = { ...decided.value }
  delete next[findingId]
  decided.value = next
}

const price = computed(() => {
  const l = listing.value
  if (!l?.priceAmount) return ''
  return l.priceCurrency && l.priceCurrency.toUpperCase() !== 'USD'
    ? `${formatNumber(l.priceAmount, locale.value)} ${l.priceCurrency}`
    : formatUsd(l.priceAmount, locale.value)
})
const photo = computed(() => listing.value?.photoUrls[0] ?? null)
const photoFailed = ref(false)
watch(photo, () => (photoFailed.value = false))
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <div class="stack group-review">
    <RouterLink :to="{ name: 'fix-queue' }" class="back small">
      <AppIcon name="back" small />{{ t('fix.group.back') }}
    </RouterLink>

    <header class="card head">
      <div class="row wrap">
        <h2>{{ checkName }}</h2>
        <FindingTags v-if="current" :action="findingAction(current)" :severity="current.severity" />
        <span class="spacer"></span>
        <span v-if="total > 0" class="small muted num" data-test="position">
          {{ t('fix.group.position', { n: n(Math.min(index + 1, total)), total: n(total) }) }}
          · {{ t('fix.group.left', { n: n(left) }) }}
        </span>
      </div>
      <p v-if="te(`fix.about.${code}`)" class="muted small about">{{ t(`fix.about.${code}`) }}</p>
      <div v-if="total > 0" class="bar" aria-hidden="true">
        <span :style="{ inlineSize: `${(decidedCount / total) * 100}%` }"></span>
      </div>
    </header>

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState
      v-else-if="done || !current"
      class="card"
      icon="check"
      :text="done ? t('fix.group.done') : t('fix.group.empty')"
      data-test="group-done"
    >
      <RouterLink :to="{ name: 'fix-queue' }" class="btn btn-small btn-primary">{{
        t('fix.group.back')
      }}</RouterLink>
    </EmptyState>

    <div v-else class="pair">
      <section class="decide stack">
        <FindingCard
          :key="current.id"
          :finding="current"
          :proposal="decided[current.id] ?? null"
          :can-decide="auth.canReview"
          @decided="onDecided"
          @undone="onUndone"
        />
        <p v-if="!auth.canReview" class="hint">{{ t('fix.review.readOnly') }}</p>
        <div class="row nav">
          <button
            type="button"
            class="btn btn-small"
            :disabled="index === 0"
            data-test="previous"
            @click="go(-1)"
          >
            <AppIcon name="back" small />{{ t('fix.group.previous') }}
          </button>
          <span class="spacer"></span>
          <button
            type="button"
            class="btn btn-small"
            :disabled="exhausted && index >= findings.length - 1"
            data-test="next"
            @click="go(1)"
          >
            {{ t('fix.group.next') }}<AppIcon name="arrow" small class="arrow" />
          </button>
        </div>
      </section>

      <section class="card listing" data-test="listing">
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
            ><bdi class="ltr">{{ current.listingRef }}</bdi></span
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
          <RouterLink
            :to="{ name: 'fix-review', params: { id: current.listingId } }"
            class="btn btn-small btn-ghost"
            data-test="open-listing"
          >
            {{ t('fix.group.listing') }}<AppIcon name="arrow" small class="arrow" />
          </RouterLink>
        </div>
      </section>
    </div>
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

.head {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.head h2 {
  margin: 0;
  font-size: 20px;
}

.head .row {
  gap: 8px;
  align-items: center;
}

.about {
  margin: 0;
}

.bar {
  overflow: hidden;
  block-size: 6px;
  border-radius: 999px;
  background: var(--line2);
}

.bar span {
  display: block;
  block-size: 100%;
  background: var(--ok);
  transition: inline-size 0.3s ease;
}

.pair {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 14px;
  align-items: start;
}

/* Desktop: the listing on the start side, the change beside it. Phones: the change first. */
@media (min-width: 900px) {
  .pair {
    grid-template-columns: minmax(0, 2fr) minmax(0, 3fr);
  }

  .listing {
    order: -1;
  }
}

.nav {
  gap: 8px;
}

.btn .arrow {
  margin-inline-start: 4px;
}

.listing {
  display: flex;
  flex-direction: column;
  gap: 12px;
  padding: 0;
  overflow: hidden;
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
  padding: 0 14px 14px;
}

.info .btn {
  align-self: flex-start;
}

.ref {
  font-weight: 600;
}

.title {
  font-size: 16px;
  overflow-wrap: anywhere;
}

@media (max-width: 899px) {
  .photo {
    aspect-ratio: 16 / 9;
  }
}
</style>
