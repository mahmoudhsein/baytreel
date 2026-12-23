<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getListing, getListingFindings, type Finding, type ListingDetail } from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import BackLink from '@/core/components/BackLink.vue'
import { factRows } from './listingFacts'
import { displayValue } from './fieldValues'
import { findingMessage } from './findings'
import ListingThumb from './ListingThumb.vue'
import { useAgencyStore } from '@/core/stores/agency'
import { formatPrice } from './price'

const { t, te, locale } = useI18n()
const route = useRoute()

const MAX_PHOTOS = 6

const listing = ref<ListingDetail | null>(null)
const findings = ref<Finding[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)

async function load(id: string) {
  loading.value = true
  errorKey.value = null
  try {
    ;[listing.value, findings.value] = await Promise.all([getListing(id), getListingFindings(id)])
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

const agencyStore = useAgencyStore()

const facts = computed(() =>
  factRows(
    listing.value?.attributes ?? {},
    listing.value?.category ?? null,
    t,
    te,
    listing.value?.title ?? null,
  ),
)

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

const websiteUrl = computed(() => listing.value?.sources.find((s) => s.url)?.url ?? null)
</script>

<template>
  <p v-if="loading && !listing" class="muted">{{ t('admin.loading') }}</p>
  <p v-else-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
  <div v-else-if="listing" class="stack">
    <BackLink :to="{ name: 'listings' }" :label="t('nav.listings')" />
    <div class="layout">
      <div class="stack">
        <div v-if="listing.photoUrls.length" class="photos" data-test="photos">
          <ListingThumb
            v-for="url in listing.photoUrls.slice(0, MAX_PHOTOS)"
            :key="url"
            :src="url"
            large
          />
        </div>

        <div class="card stack">
          <div class="row wrap">
            <span v-if="listing.dealType" class="badge badge-sea">{{
              t(`listings.deal.${listing.dealType}`)
            }}</span>
            <span
              :class="['badge', listing.status === 'active' ? 'badge-ok' : 'badge-amber']"
              data-test="status"
              >{{ t(`listings.status.${listing.status}`) }}</span
            >
            <bdi v-if="listing.ref" class="ref ltr" data-test="ref">{{ listing.ref }}</bdi>
            <span class="spacer"></span>
            <bdi v-if="price" class="price num" dir="auto" data-test="price">{{ price }}</bdi>
          </div>
          <h2 class="title">
            <bdi>{{ listing.title || t('listings.untitled') }}</bdi>
          </h2>
          <p v-if="listing.location" class="muted small location">
            <bdi>{{ listing.location }}</bdi>
          </p>
          <dl class="facts" data-test="facts">
            <div v-for="fact in facts" :key="fact.name" :class="{ 'is-empty': !fact.value }">
              <dt>{{ fact.label }}</dt>
              <dd>{{ fact.value || t('listings.emptyValue') }}</dd>
            </div>
          </dl>
        </div>

        <div v-if="listing.description" class="card">
          <h2>{{ t('listings.description') }}</h2>
          <p class="description" dir="auto">{{ listing.description }}</p>
        </div>
      </div>

      <div class="stack">
        <div class="card" data-test="findings">
          <h2>
            <AppIcon name="alert" />{{ t('listings.openFindings') }}
            <span v-if="findings.length" class="badge badge-bad">{{ findings.length }}</span>
          </h2>
          <p v-if="!findings.length" class="muted small" data-test="no-findings">
            {{ t('listings.noFindings') }}
          </p>
          <ul v-else class="plain-list">
            <li v-for="finding in findings" :key="finding.id" class="finding">
              <span>{{ findingMessage(finding, t, te) }}</span>
              <span v-if="finding.suggestedValue" class="small suggestion">
                {{ t('findings.suggested') }}:
                <bdi dir="auto">{{
                  displayValue(finding.field, finding.suggestedValue, t, te)
                }}</bdi>
              </span>
            </li>
          </ul>
          <RouterLink
            v-if="findings.length && agencyStore.has('fix')"
            :to="{ name: 'fix-review', params: { id: listing.id } }"
            class="btn btn-primary"
            data-test="review-in-fix"
            >{{ t('listings.reviewInFix') }}</RouterLink
          >
        </div>

        <a
          v-if="websiteUrl"
          :href="websiteUrl"
          class="btn"
          target="_blank"
          rel="noopener noreferrer"
          data-test="view-on-site"
          ><AppIcon name="link" small />{{ t('listings.viewOnWebsite') }}</a
        >
      </div>
    </div>
  </div>
</template>

<style scoped>
.layout {
  display: grid;
  gap: 14px;
}

@media (min-width: 1040px) {
  .layout {
    grid-template-columns: minmax(0, 1.6fr) minmax(0, 1fr);
    align-items: start;
  }
}

.photos {
  display: grid;
  grid-auto-columns: minmax(70%, 1fr);
  grid-auto-flow: column;
  gap: 8px;
  overflow-x: auto;
  scroll-snap-type: x mandatory;
}

@media (min-width: 620px) {
  .photos {
    grid-auto-columns: calc((100% - 16px) / 3);
  }
}

.photos > * {
  scroll-snap-align: start;
}

.ref {
  color: var(--soft);
  font-size: 14px;
  font-weight: 600;
}

.price {
  font-size: 20px;
  font-weight: 600;
}

/* A block, not the card heading's flex row, so a long title lines up with the page's direction. */
.title {
  display: block;
  font-size: 18px;
}

.location {
  margin: -8px 0 0;
}

.description {
  margin: 0;
  white-space: pre-line;
}

.plain-list {
  display: grid;
  gap: 12px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.finding,
.source,
.finding {
  padding-block-end: 10px;
  border-block-end: 1px solid var(--line2);
}

.suggestion {
  color: var(--ok);
}
</style>
