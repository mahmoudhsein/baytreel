<script setup lang="ts">
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import type { ListingSummary } from '@/api/listings'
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
    <span class="main">
      <span class="row wrap top">
        <bdi v-if="listing.ref" class="ref ltr">{{ listing.ref }}</bdi>
        <span v-if="listing.dealType" class="badge badge-sea">{{
          t(`listings.deal.${listing.dealType}`)
        }}</span>
        <span v-if="listing.status !== 'active'" class="badge badge-amber">{{
          t(`listings.status.${listing.status}`)
        }}</span>
      </span>
      <span class="title">{{ listing.title || t('listings.untitled') }}</span>
      <span class="muted small">
        <template v-if="listing.location">{{ listing.location }}</template>
        <template v-if="listing.location && listing.priceAmount !== null"> · </template>
        <bdi v-if="listing.priceAmount !== null" class="num">{{
          formatPrice(listing.priceAmount, listing.priceCurrency, null, locale, t)
        }}</bdi>
      </span>
    </span>
    <span
      v-if="listing.openFindings"
      class="badge badge-bad"
      data-test="finding-count"
      :aria-label="t('listings.openFindingsCount', { n: listing.openFindings })"
      >{{ listing.openFindings }}</span
    >
  </RouterLink>
</template>

<style scoped>
.listing-row {
  display: flex;
  align-items: center;
  gap: 10px;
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
}

.top {
  gap: 6px;
}

.ref {
  font-size: 13px;
  font-weight: 600;
  color: var(--soft);
  font-variant-numeric: tabular-nums;
}

.title {
  overflow: hidden;
  font-weight: 500;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
