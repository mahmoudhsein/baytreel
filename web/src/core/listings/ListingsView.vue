<script setup lang="ts">
import EmptyState from '@/core/components/EmptyState.vue'
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { listListings, type ListingPage, type ListingQuery } from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import { formatNumber } from '@/core/format'
import { useAgencyStore } from '@/core/stores/agency'
import ListingRow from './ListingRow.vue'
import SyncButton from './SyncButton.vue'

// BaytReel Fix's check button sits on this page for agencies that have Fix; others never load it.
const CheckListings = defineAsyncComponent(() => import('@/fix/RunCard.vue'))
const agencyStore = useAgencyStore()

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
/** The query the shown result belongs to; while another one loads, the old rows are dimmed, never passed off as its answer. */
const shownKey = ref<string | null>(null)
const currentKey = computed(() => JSON.stringify([filter.value, page.value, refQuery.value]))
const stale = computed(() => loading.value && shownKey.value !== currentKey.value)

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

/** Filters can change while a page loads; only the latest request's answer is shown. */
let latest = 0

/** The check line is read again when a sync finishes: its checks are queued a moment later. */
const checkKey = ref(0)
function synced() {
  checkKey.value++
  void load()
}

async function load() {
  const request = ++latest
  const key = currentKey.value
  loading.value = true
  errorKey.value = null
  try {
    const answer = await listListings({
      ...filters[filter.value],
      ref: refQuery.value || undefined,
      page: page.value,
    })
    if (request !== latest) return
    result.value = answer
    shownKey.value = key
  } catch (error) {
    if (request === latest) errorKey.value = errorMessageKey(error)
  } finally {
    if (request === latest) loading.value = false
  }
}

watch([filter, page, refQuery], load, { immediate: true })

// Keep the box in step with the address (back button, a link with ?ref=).
watch(refQuery, (value) => {
  if (value !== search.value.trim()) search.value = value
})

/** Emptying the box (its × or deleting the text) shows every listing again, no Search press needed. */
function onSearchInput() {
  if (search.value.trim() === '' && refQuery.value) go({ ref: '', page: 1 })
}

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
        @input="onSearchInput"
      />
      <button class="btn" type="submit">{{ t('listings.search') }}</button>
    </form>

    <div class="row wrap upkeep">
      <SyncButton @finished="synced" />
      <CheckListings v-if="agencyStore.has('fix')" :key="checkKey" @finished="load" />
    </div>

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
    <p
      v-else-if="loading && (!result || (stale && result.items.length === 0))"
      class="muted"
      data-test="loading"
    >
      {{ t('admin.loading') }}
    </p>
    <EmptyState
      v-else-if="result && result.items.length === 0"
      class="card"
      :icon="refQuery || filter !== 'all' ? 'search' : 'list'"
      :text="refQuery || filter !== 'all' ? t('listings.noMatch') : t('listings.empty')"
      data-test="empty"
    />
    <template v-else-if="result">
      <div :class="['card', 'list', { stale }]" :aria-busy="loading" data-test="listings">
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
.upkeep {
  gap: 8px 14px;
  align-items: center;
}

.list {
  padding-block: 2px;
  transition: opacity 0.15s;
}

/* Rows of the previous filter while the new one loads: dimmed and not clickable. */
.list.stale {
  opacity: 0.45;
  pointer-events: none;
}
</style>
