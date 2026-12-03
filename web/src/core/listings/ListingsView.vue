<script setup lang="ts">
import EmptyState from '@/core/components/EmptyState.vue'
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { listListings, type ListingPage, type ListingQuery } from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import { formatNumber } from '@/core/format'
import ListingRow from './ListingRow.vue'

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()

/** Quick filters; "possibly removed" is never hidden, so it gets its own chip. */
const filters = {
  all: {},
  sale: { dealType: 'sale' },
  rent: { dealType: 'rent' },
  findings: { hasFindings: true },
  possibly_removed: { status: 'possibly_removed' },
} satisfies Record<string, ListingQuery>
type Filter = keyof typeof filters

const filter = computed<Filter>(() => {
  const value = String(route.query.filter ?? 'all')
  return value in filters ? (value as Filter) : 'all'
})
const page = computed(() => Math.max(1, Number(route.query.page) || 1))
const refQuery = computed(() => String(route.query.ref ?? ''))

const search = ref(refQuery.value)
const result = ref<ListingPage | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)

function go(changes: { filter?: Filter; page?: number; ref?: string }) {
  const next = { filter: filter.value, page: page.value, ref: refQuery.value, ...changes }
  void router.replace({
    query: {
      ...(next.filter !== 'all' ? { filter: next.filter } : {}),
      ...(next.page > 1 ? { page: String(next.page) } : {}),
      ...(next.ref ? { ref: next.ref } : {}),
    },
  })
}

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    result.value = await listListings({
      ...filters[filter.value],
      ref: refQuery.value || undefined,
      page: page.value,
    })
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

watch([filter, page, refQuery], load, { immediate: true })

const range = computed(() => {
  const r = result.value
  if (!r || r.total === 0) return null
  const from = (r.page - 1) * r.pageSize + 1
  return {
    from: formatNumber(from, locale.value),
    to: formatNumber(Math.min(r.total, r.page * r.pageSize), locale.value),
    total: formatNumber(r.total, locale.value),
  }
})
const hasNext = computed(
  () => !!result.value && result.value.page * result.value.pageSize < result.value.total,
)
</script>

<template>
  <section class="stack">
    <form class="row" role="search" @submit.prevent="go({ ref: search.trim(), page: 1 })">
      <label for="listing-search" class="visually-hidden">{{ t('listings.searchLabel') }}</label>
      <input
        id="listing-search"
        v-model="search"
        class="input"
        type="search"
        dir="ltr"
        autocomplete="off"
        :placeholder="t('listings.searchPlaceholder')"
        data-test="search"
      />
      <button class="btn" type="submit">{{ t('listings.search') }}</button>
    </form>

    <div class="chips" role="group" :aria-label="t('listings.filters')">
      <button
        v-for="(_, key) in filters"
        :key="key"
        type="button"
        class="chip"
        :aria-pressed="filter === key"
        :data-test="`filter-${key}`"
        @click="go({ filter: key, page: 1 })"
      >
        {{ t(`listings.filter.${key}`) }}
      </button>
    </div>

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading && !result" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState
      v-else-if="result && result.items.length === 0"
      class="card"
      :icon="refQuery || filter !== 'all' ? 'search' : 'list'"
      :text="refQuery || filter !== 'all' ? t('listings.noMatch') : t('listings.empty')"
      data-test="empty"
    />
    <template v-else-if="result">
      <div class="card list" :aria-busy="loading" data-test="listings">
        <ListingRow v-for="listing in result.items" :key="listing.id" :listing="listing" />
      </div>
      <div class="row small muted">
        <span v-if="range" class="spacer" data-test="range">{{ t('listings.range', range) }}</span>
        <button
          type="button"
          class="btn btn-small"
          :disabled="page <= 1"
          data-test="prev"
          @click="go({ page: page - 1 })"
        >
          {{ t('listings.previous') }}
        </button>
        <button
          type="button"
          class="btn btn-small"
          :disabled="!hasNext"
          data-test="next"
          @click="go({ page: page + 1 })"
        >
          {{ t('listings.next') }}
        </button>
      </div>
    </template>
  </section>
</template>

<style scoped>
.list {
  padding-block: 2px;
}
</style>
