<script setup lang="ts">
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import type { ListingSummary } from '@/api/listings'
import ListingThumb from './ListingThumb.vue'
import { formatPrice } from './price'

defineProps<{ listing: ListingSummary }>()
const { t, locale } = useI18n()
</script>

<template>
  <RouterLink
    :to="{ name: 'listing', params: { id: listing.id } }"
    class="listing-row"
    :data-test="`listing-${listing.id}`"
  >
    <ListingThumb :src="listing.photoUrl" />
    <span class="main">
      <!-- The clamped box takes the title's own direction, so a cut-off English title ends with
           "…" on its right even in Arabic. -->
      <span class="title" dir="auto" data-test="title">{{
        listing.title || t('listings.untitled')
      }}</span>
      <span class="muted small meta">
        <bdi v-if="listing.location">{{ listing.location }}</bdi>
        <template v-if="listing.location && listing.ref"> · </template>
        <bdi v-if="listing.ref" class="ref" dir="ltr">{{ listing.ref }}</bdi>
      </span>
      <span v-if="listing.dealType || listing.status !== 'active'" class="row wrap badges">
        <span v-if="listing.dealType" class="badge badge-sea">{{
          t(`listings.deal.${listing.dealType}`)
        }}</span>
        <span v-if="listing.status !== 'active'" class="badge badge-amber">{{
          t(`listings.status.${listing.status}`)
        }}</span>
      </span>
    </span>
    <span class="end">
      <bdi v-if="listing.priceAmount !== null" class="price num" dir="auto">{{
        formatPrice(listing.priceAmount, listing.priceCurrency, null, locale, t)
      }}</bdi>
      <span
        v-if="listing.openFindings"
        class="badge badge-bad"
        data-test="finding-count"
        :aria-label="t('listings.openFindingsCount', { n: listing.openFindings })"
        >{{ t('listings.findingsCount', { n: listing.openFindings }, listing.openFindings) }}</span
      >
    </span>
  </RouterLink>
</template>

<style scoped>
.listing-row {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 10px 2px;
  border-block-end: 1px solid var(--line2);
  color: var(--ink);
  text-decoration: none;
}

.listing-row:last-child {
  border-block-end: 0;
}

.main {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 2px;
  min-inline-size: 0;
}

.title {
  display: -webkit-box;
  overflow: hidden;
  font-weight: 500;
  overflow-wrap: anywhere;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
}

.meta {
  overflow-wrap: anywhere;
}

.ref {
  font-variant-numeric: tabular-nums;
}

.badges {
  gap: 6px;
  margin-block-start: 2px;
}

.end {
  display: flex;
  flex: none;
  flex-direction: column;
  align-items: flex-end;
  gap: 4px;
  max-inline-size: 40%;
}

.price {
  font-weight: 700;
  white-space: nowrap;
}
</style>
