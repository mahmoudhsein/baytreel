<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getProposals, getQueue, type Proposal } from '@/api/fix'
import { getListing, getListingFindings, type Finding, type ListingDetail } from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { useAuthStore } from '@/core/stores/auth'
import { fieldLabel, severityOrder } from '@/core/listings/findings'
import { formatPrice } from '@/core/listings/price'
import FindingCard from './FindingCard.vue'

/**
 * The listing review (architecture §5, step 4): the listing as published beside each finding and
 * its proposed change. Agents and up decide; viewers and support views see the same page read-only.
 */
const { t, te, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

const facts = ['property_type', 'bedrooms', 'bathrooms', 'size_sqm', 'floor']

const listing = ref<ListingDetail | null>(null)
const findings = ref<Finding[]>([])
const proposals = ref<Proposal[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)
const findingNext = ref(false)

async function load(id: string) {
  loading.value = true
  errorKey.value = null
  try {
    ;[listing.value, findings.value, proposals.value] = await Promise.all([
      getListing(id),
      getListingFindings(id, true),
      getProposals(id),
    ])
  } catch (error) {
    listing.value = null
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

watch(
  () => String(route.params.id),
  (id) => void load(id),
  { immediate: true },
)

const byFinding = computed(() => new Map(proposals.value.map((p) => [p.findingId, p])))

/** Open findings first (worst first), then decided ones, then ones a later sync resolved. */
const ordered = computed(() => {
  const rank = (f: Finding) =>
    f.status === 'resolved' ? 2 : byFinding.value.has(f.id) || f.status !== 'open' ? 1 : 0
  return [...findings.value].sort(
    (a, b) => rank(a) - rank(b) || severityOrder[a.severity] - severityOrder[b.severity],
  )
})

const openCount = computed(
  () => findings.value.filter((f) => f.status === 'open' && !byFinding.value.has(f.id)).length,
)

function onDecided(proposal: Proposal) {
  proposals.value = [...proposals.value.filter((p) => p.findingId !== proposal.findingId), proposal]
  const finding = findings.value.find((f) => f.id === proposal.findingId)
  if (finding) finding.status = proposal.status === 'rejected' ? 'rejected' : 'accepted'
}

function onUndone(findingId: string) {
  proposals.value = proposals.value.filter((p) => p.findingId !== findingId)
  const finding = findings.value.find((f) => f.id === findingId)
  if (finding) finding.status = 'open'
}

/** The worst listing still in the queue that isn't this one. */
async function next() {
  findingNext.value = true
  try {
    const queue = await getQueue({ page: 1 })
    const item = queue.items.find((i) => i.listingId !== listing.value?.id)
    await router.push(
      item ? { name: 'fix-review', params: { id: item.listingId } } : { name: 'fix-queue' },
    )
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    findingNext.value = false
  }
}

const price = computed(() =>
  listing.value
    ? formatPrice(
        listing.value.priceAmount,
        listing.value.priceCurrency,
        listing.value.pricePeriod,
        locale.value,
        t,
      )
    : '',
)

const factRows = computed(() =>
  facts.map((name) => {
    const raw = listing.value?.attributes[name]
    const key = `listings.values.${name}.${String(raw)}`
    const value =
      raw === null || raw === undefined || raw === ''
        ? ''
        : te(key)
          ? t(key)
          : name === 'size_sqm'
            ? t('listings.sqm', { n: raw })
            : String(raw)
    return { name, label: fieldLabel(name, t, te), value }
  }),
)

const websiteUrl = computed(() => listing.value?.sources.find((s) => s.url)?.url ?? null)
</script>

<template>
  <p v-if="loading && !listing" class="muted">{{ t('admin.loading') }}</p>
  <p v-else-if="errorKey && !listing" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
  <div v-else-if="listing" class="stack">
    <RouterLink :to="{ name: 'fix-queue' }" class="back small">
      <AppIcon name="back" small flip />{{ t('fix.review.backToQueue') }}
    </RouterLink>
    <div class="layout">
      <div class="card stack listing" data-test="listing">
        <img
          v-if="listing.photoUrls[0]"
          :src="listing.photoUrls[0]"
          :alt="t('listings.photoN', { n: 1 })"
          class="cover"
          referrerpolicy="no-referrer"
        />
        <div class="row wrap">
          <span v-if="listing.dealType" class="badge badge-sea">{{
            t(`listings.deal.${listing.dealType}`)
          }}</span>
          <bdi v-if="listing.ref" class="ref ltr" data-test="ref">{{ listing.ref }}</bdi>
          <span class="spacer"></span>
          <bdi v-if="price" class="price num">{{ price }}</bdi>
        </div>
        <h2 class="title" dir="auto">{{ listing.title || t('listings.untitled') }}</h2>
        <p v-if="listing.location" class="muted small location">{{ listing.location }}</p>
        <dl class="facts">
          <div v-for="fact in factRows" :key="fact.name" :class="{ 'is-empty': !fact.value }">
            <dt>{{ fact.label }}</dt>
            <dd>{{ fact.value || t('listings.emptyValue') }}</dd>
          </div>
        </dl>
        <p v-if="listing.description" class="description small" dir="auto">
          {{ listing.description }}
        </p>
        <div class="row wrap">
          <a
            v-if="websiteUrl"
            :href="websiteUrl"
            class="btn btn-small"
            target="_blank"
            rel="noopener noreferrer"
            data-test="view-on-site"
            ><AppIcon name="link" small />{{ t('listings.viewOnWebsite') }}</a
          >
          <RouterLink
            :to="{ name: 'listing', params: { id: listing.id } }"
            class="btn btn-small btn-ghost"
          >
            {{ t('fix.review.fullListing') }}
          </RouterLink>
        </div>
      </div>

      <div class="stack">
        <p v-if="!auth.canReview" class="banner banner-sea" data-test="read-only">
          <AppIcon name="eye" />{{
            auth.currentAgency?.readOnly
              ? t('errors.impersonation_read_only')
              : t('fix.review.readOnly')
          }}
        </p>
        <div class="row">
          <h2 class="spacer">{{ t('fix.review.findings') }}</h2>
          <span class="muted small" data-test="open-count">{{
            t('fix.review.openCount', { n: openCount }, openCount)
          }}</span>
        </div>
        <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
        <p v-if="!findings.length" class="muted">{{ t('listings.noFindings') }}</p>
        <FindingCard
          v-for="finding in ordered"
          :key="finding.id"
          :finding="finding"
          :proposal="byFinding.get(finding.id) ?? null"
          :can-decide="auth.canReview"
          @decided="onDecided"
          @undone="onUndone"
        />
        <div
          v-if="openCount === 0 && findings.length"
          class="banner banner-ok"
          data-test="all-done"
        >
          <AppIcon name="check" />
          <span class="spacer">{{ t('fix.review.allDone') }}</span>
          <button
            type="button"
            class="btn btn-small btn-primary"
            :disabled="findingNext"
            data-test="next-listing"
            @click="next"
          >
            {{ t('fix.review.nextListing') }}
          </button>
        </div>
        <p class="hint">{{ t('fix.review.hint') }}</p>
      </div>
    </div>
  </div>
</template>

<style scoped>
.back {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  align-self: flex-start;
  color: var(--sea);
  text-decoration: none;
}

.layout {
  display: grid;
  gap: 14px;
}

@media (min-width: 1040px) {
  .layout {
    grid-template-columns: minmax(0, 1fr) minmax(0, 1.5fr);
    align-items: start;
  }

  .listing {
    position: sticky;
    inset-block-start: 70px;
  }
}

.cover {
  inline-size: 100%;
  aspect-ratio: 16 / 9;
  border-radius: var(--radius-sm);
  background: var(--line2);
  object-fit: cover;
}

.ref {
  color: var(--soft);
  font-size: 14px;
  font-weight: 600;
}

.price {
  font-size: 18px;
  font-weight: 600;
}

.title {
  font-size: 17px;
}

.location {
  margin: -8px 0 0;
}

.facts {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(7rem, 1fr));
  gap: 8px 12px;
  margin: 0;
}

.facts div {
  display: flex;
  flex-direction: column;
}

.facts dt {
  color: var(--soft);
  font-size: 12px;
}

.facts dd {
  margin: 0;
  font-weight: 600;
}

.facts .is-empty dd {
  color: var(--soft);
  font-weight: 400;
}

.description {
  display: -webkit-box;
  margin: 0;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 6;
  line-clamp: 6;
  white-space: pre-line;
}
</style>
