<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { type LeadSearch, type PropertyMatch } from '@/api/assistant'
import { formatNumber, formatUsd } from '@/core/format'

/**
 * What the lead asked for, as BaytReel understood it, and the agency's own listings that fit
 * (docs/assistant-plan.md, step 2). The listings come from a plain search; nothing is sent to the lead.
 */
const props = defineProps<{ search: LeadSearch; busy: boolean }>()
defineEmits<{ retry: [] }>()
const { t, locale } = useI18n()

/** Only the first few matches are shown; "See more listings" reveals every other match of the requirements. */
const SHOWN = 3
const expanded = ref(false)
const shown = computed(() =>
  expanded.value ? props.search.matches : props.search.matches.slice(0, SHOWN),
)

/** The requirements as label and value rows; anything the lead didn't say is left out. */
const rows = computed(() => {
  const w = props.search.wants
  if (!w) return []
  const lookingFor = [w.category, w.dealType ? t(`assistant.search.${w.dealType}`) : null].filter(
    (part): part is string => !!part,
  )
  return [
    { key: 'lookingFor', value: lookingFor.join(' · ') },
    {
      key: 'budget',
      value:
        w.maxPrice !== null
          ? t('assistant.search.upTo', { amount: formatUsd(w.maxPrice, locale.value, 0) })
          : t('assistant.search.notProvided'),
    },
    { key: 'area', value: w.area ?? '' },
    { key: 'bedrooms', value: w.bedrooms !== null ? formatNumber(w.bedrooms, locale.value) : '' },
  ].filter((r) => r.value)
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
  <template v-if="search.state !== 'none'">
    <section
      v-if="search.state === 'searching' || search.state === 'failed'"
      class="card block"
      data-test="lead-search"
    >
      <p
        v-if="search.state === 'searching'"
        class="muted"
        role="status"
        data-test="search-searching"
      >
        {{ t('assistant.search.searching') }}
      </p>
      <template v-else>
        <p class="error-text" role="alert" data-test="search-failed">{{ t(errorKey) }}</p>
        <button
          type="button"
          class="btn"
          :disabled="busy"
          data-test="search-retry"
          @click="$emit('retry')"
        >
          {{ t('assistant.search.retry') }}
        </button>
      </template>
    </section>
    <template v-else>
      <section class="card block" data-test="lead-search">
        <h3>{{ t('assistant.search.requirements') }}</h3>
        <dl v-if="rows.length" class="wants" data-test="search-wants">
          <div v-for="r in rows" :key="r.key">
            <dt class="muted">{{ t(`assistant.search.wants.${r.key}`) }}</dt>
            <dd dir="auto">{{ r.value }}</dd>
          </div>
        </dl>
        <p v-else class="muted" data-test="search-wants">
          {{ t('assistant.search.nothingStated') }}
        </p>
      </section>

      <section class="card block" data-test="lead-matches">
        <h3>{{ t('assistant.search.title') }}</h3>
        <ul v-if="search.matches.length" class="list" data-test="search-results">
          <li v-for="m in shown" :key="m.id" class="match" :data-test="`match-${m.ref}`">
            <span class="ref muted small">
              <bdi v-if="m.ref" dir="ltr">{{ t('assistant.search.ref', { ref: m.ref }) }}</bdi>
            </span>
            <b dir="auto">{{ m.title ?? m.ref }}</b>
            <span class="price">{{ price(m) }}</span>
            <span class="muted small" dir="auto">
              <template v-if="m.location">{{ m.location }}</template>
              <template v-if="m.location && m.bedrooms !== null"> · </template>
              <template v-if="m.bedrooms !== null">{{
                t('assistant.search.beds', { n: formatNumber(m.bedrooms, locale) })
              }}</template>
            </span>
            <RouterLink :to="{ name: 'listing', params: { id: m.id } }" data-test="match-open">{{
              t('assistant.search.open')
            }}</RouterLink>
          </li>
        </ul>
        <p v-else class="muted" data-test="search-none">{{ t('assistant.search.none') }}</p>
        <button
          v-if="!expanded && search.matches.length > SHOWN"
          type="button"
          class="btn"
          data-test="search-more"
          @click="expanded = true"
        >
          {{ t('assistant.search.more') }}
        </button>
      </section>
    </template>
  </template>
</template>

<style scoped>
.block {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.block h3 {
  margin: 0;
}

.wants {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin: 0;
}

.wants dt {
  font-size: 14px;
}

.wants dd {
  margin: 0;
  font-weight: 600;
}

.list {
  display: flex;
  flex-direction: row;
  gap: 10px;
  margin: 0;
  padding: 0 0 8px;
  list-style: none;
  overflow-x: auto;
  scroll-snap-type: inline mandatory;
  overscroll-behavior-inline: contain;
}

.match {
  flex: 0 0 min(240px, 78%);
  scroll-snap-align: start;
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 4px;
  padding: 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius);
}

.price {
  color: var(--sea);
  font-weight: 600;
}

.small {
  font-size: 13px;
}
</style>
