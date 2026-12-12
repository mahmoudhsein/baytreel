<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { LeadSearch, PropertyMatch } from '@/api/assistant'
import ListingThumb from '@/core/listings/ListingThumb.vue'
import { formatNumber, formatUsd } from '@/core/format'

/**
 * What the lead asked for, as BaytReel understood it, and the agency's own listings that fit
 * (docs/assistant-plan.md, step 2). The listings come from a plain search; nothing is sent to the lead.
 */
const props = defineProps<{ search: LeadSearch; busy: boolean }>()
defineEmits<{ retry: [] }>()
const { t, locale } = useI18n()

const understood = computed(() => {
  const w = props.search.wants
  if (!w) return []
  return [
    w.dealType ? t(`assistant.search.${w.dealType}`) : null,
    w.category,
    w.area,
    w.maxPrice !== null ? t('assistant.search.upTo', { amount: formatUsd(w.maxPrice, locale.value, 0) }) : null,
    w.bedrooms !== null ? t('assistant.search.beds', { n: formatNumber(w.bedrooms, locale.value) }) : null,
  ].filter((part): part is string => !!part)
})

const errorKey = computed(() =>
  props.search.error === 'budget_exceeded' ? 'assistant.search.budget' : 'assistant.search.failed',
)

function price(m: PropertyMatch): string {
  if (m.priceAmount === null) return t('assistant.search.noPrice')
  const amount = formatUsd(m.priceAmount, locale.value, 0)
  return m.pricePeriod === 'monthly' ? t('assistant.search.perMonth', { amount }) : amount
}
</script>

<template>
  <section v-if="search.state !== 'none'" class="card matches" data-test="lead-search">
    <h3>{{ t('assistant.search.title') }}</h3>
    <p v-if="search.state === 'searching'" class="muted" role="status" data-test="search-searching">
      {{ t('assistant.search.searching') }}
    </p>
    <template v-else-if="search.state === 'failed'">
      <p class="error" role="alert" data-test="search-failed">{{ t(errorKey) }}</p>
      <button type="button" class="btn" :disabled="busy" data-test="search-retry" @click="$emit('retry')">
        {{ t('assistant.search.retry') }}
      </button>
    </template>
    <template v-else>
      <p class="muted" data-test="search-wants">
        {{ understood.length ? t('assistant.search.understood', { wants: understood.join(' · ') }) : t('assistant.search.nothingStated') }}
      </p>
      <ul v-if="search.matches.length" class="list" data-test="search-results">
        <li v-for="m in search.matches" :key="m.id" class="match" :data-test="`match-${m.ref}`">
          <ListingThumb :src="m.photoUrl" />
          <span class="text">
            <b dir="auto">{{ m.title ?? m.ref }}</b>
            <span class="muted small">
              {{ price(m) }}<template v-if="m.location"> · {{ m.location }}</template>
              <template v-if="m.bedrooms !== null"> · {{ t('assistant.search.beds', { n: formatNumber(m.bedrooms, locale) }) }}</template>
            </span>
            <span class="muted small">
              <bdi v-if="m.ref" dir="ltr">{{ m.ref }}</bdi>
              <template v-if="m.listingUrl">
                · <a :href="m.listingUrl" target="_blank" rel="noopener noreferrer">{{ t('assistant.search.open') }}</a>
              </template>
            </span>
          </span>
        </li>
      </ul>
      <p v-else class="muted" data-test="search-none">{{ t('assistant.search.none') }}</p>
    </template>
  </section>
</template>

<style scoped>
.matches {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.matches h3 {
  margin: 0;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.match {
  display: flex;
  align-items: center;
  gap: 12px;
}

.text {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
}

.small {
  font-size: 13px;
}
</style>
