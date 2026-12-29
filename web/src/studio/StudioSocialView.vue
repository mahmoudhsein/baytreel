<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPostListings, getPosts, type PostableSyncedListing, type PostsOverview } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime } from '@/core/format'
import StepIndicator from '@/core/components/StepIndicator.vue'
import StudioNewPostView from './StudioNewPostView.vue'

/**
 * Studio's Social page (architecture §6.2), a stepper: 1 Choose a listing (approved drafts, or the agency's own
 * listings; only ones with photos), 2 Post settings (where, language, caption), 3 Preview and Share. Posts already made
 * are on the Recent posts page. Posting is manual: staff copy the caption and download the cover.
 * The person can go back to any step already reached; choosing another listing starts again from step 2.
 */
const { t, te, locale } = useI18n()
const route = useRoute()
const newFor = computed(() => (route.name === 'studio-post-new' ? String(route.params.draftId) : null))
const newForListing = computed(() => (route.name === 'studio-post-new-listing' ? String(route.params.listingId) : null))
const chosenId = computed(() => newFor.value ?? newForListing.value)

const stepList = computed(() => [
  { key: 'choose', label: t('studio.social.step.choose') },
  { key: 'settings', label: t('studio.social.step.settings') },
  { key: 'share', label: t('studio.social.step.share') },
])
/** The step on screen (0 Choose, 1 Settings, 2 Share) and the furthest one reached for this listing. */
const step = ref(chosenId.value ? 1 : 0)
const reached = ref(step.value)
watch(step, (value) => {
  reached.value = Math.max(reached.value, value)
})
/** A different listing (or none) resets the later steps: the page is a new post. */
watch(chosenId, (id) => {
  step.value = id ? 1 : 0
  reached.value = step.value
})
const draftsWithPhotos = computed(() => (overview.value?.listings ?? []).filter((l) => l.cover))

/** The agency's scraped title often chains description/area/REF with slashes; the card shows only the first part. */
function primaryTitle(title: string) {
  return (title.split('/')[0] ?? title).trim()
}

/** Drafts that were approved, or the agency's own listings (only those with photos). */
const source = ref<'drafts' | 'listings'>(route.name === 'studio-post-new' ? 'drafts' : 'listings')
function listingKind(l: PostableSyncedListing) {
  const key = l.category?.trim().toLowerCase().replace(/\s+/g, '_')
  const type = key && te(`listings.values.property_type.${key}`) ? t(`listings.values.property_type.${key}`) : l.category
  const deal = l.dealType === 'sale' || l.dealType === 'rent' ? t(`listings.deal.${l.dealType}`) : null
  return [type, deal].filter(Boolean).join(' · ')
}
function listingPrice(l: PostableSyncedListing) {
  if (l.priceAmount == null || !l.priceCurrency) return ''
  let price = `${l.priceCurrency} ${l.priceAmount.toLocaleString(locale.value)}`
  if (/^[A-Z]{3}$/.test(l.priceCurrency)) {
    try { price = new Intl.NumberFormat(locale.value, { style: 'currency', currency: l.priceCurrency, maximumFractionDigits: 0 }).format(l.priceAmount) } catch { /* Keep the source currency. */ }
  }
  return l.pricePeriod === 'monthly' || l.pricePeriod === 'yearly' ? t(`listings.per.${l.pricePeriod}`, { price }) : price
}
const query = ref('')
const myListings = ref<PostableSyncedListing[] | null>(null)
const listingsError = ref<string | null>(null)
let searchTimer: ReturnType<typeof setTimeout> | undefined

async function loadListings() {
  listingsError.value = null
  try {
    myListings.value = await getPostListings(query.value)
  } catch (e) {
    listingsError.value = errorMessageKey(e)
  }
}
watch(source, (value) => {
  if (value === 'listings' && myListings.value === null) void loadListings()
})
watch(query, () => {
  clearTimeout(searchTimer)
  searchTimer = setTimeout(() => void loadListings(), 300)
})
onBeforeUnmount(() => clearTimeout(searchTimer))

const overview = ref<PostsOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
/** Reload the list when a post is made or another opens, so a new post shows up on the left. */
async function refresh() {
  try {
    overview.value = await getPosts()
  } catch {
    // Background read; the open page shows its own errors.
  }
}
watch(() => route.fullPath, () => void refresh())

onMounted(async () => {
  try {
    overview.value = await getPosts()
    if (source.value === 'listings') void loadListings()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="shell">
    <p v-if="errorKey" class="error-text" role="alert" data-test="social-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
      <StepIndicator :steps="stepList" :current="step" :reached="reached" @select="step = $event" />
      <div v-show="step === 0" class="list-pane">
      <h2>{{ t('studio.social.makeFor') }}</h2>
      <div class="tabs tabs-segmented" role="tablist" data-test="social-source">
        <button
          v-for="name in ['listings', 'drafts'] as const"
          :key="name"
          type="button"
          role="tab"
          class="tab"
          :aria-selected="source === name"
          :data-test="`social-source-${name}`"
          @click="source = name"
        >
          {{ t(`studio.social.source.${name}`) }}
        </button>
      </div>

      <template v-if="source === 'drafts'">
        <ul v-if="draftsWithPhotos.length" class="list" data-test="social-listings">
          <li v-for="l in draftsWithPhotos" :key="l.id">
            <RouterLink
              :to="{ name: 'studio-post-new', params: { draftId: l.id } }"
              class="card item"
              :class="{ open: l.id === newFor }"
              :data-test="`social-make-${l.id}`"
            >
              <span class="thumb">
                <img v-if="l.cover" :src="l.cover" alt="" />
                <AppIcon v-else name="image" />
              </span>
              <span class="text">
                <b :title="l.title" class="truncate">{{ l.title }}</b>
                <span class="muted small truncate">{{ formatDateTime(l.approvedAt, locale) }}</span>
              </span>
              <AppIcon name="arrow" small flip />
            </RouterLink>
          </li>
        </ul>
        <EmptyState v-else icon="image" :text="t('studio.social.noListings')" data-test="social-no-listings" />
      </template>

      <template v-else>
        <label class="search">
          <AppIcon name="search" small />
          <input
            v-model="query"
            class="input"
            type="search"
            dir="auto"
            :placeholder="t('studio.social.searchListings')"
            :aria-label="t('studio.social.searchListings')"
            data-test="social-listing-search"
          />
        </label>
        <p v-if="listingsError" class="error-text" role="alert" data-test="social-listings-error">{{ t(listingsError) }}</p>
        <p v-else-if="myListings === null" class="muted">…</p>
        <ul v-else-if="myListings.length" class="list" data-test="social-my-listings">
          <li v-for="l in myListings" :key="l.id">
            <RouterLink
              :to="{ name: 'studio-post-new-listing', params: { listingId: l.id } }"
              class="card item"
              :class="{ open: l.id === newForListing }"
              :data-test="`social-make-listing-${l.id}`"
            >
              <span class="thumb">
                <img v-if="l.cover" :src="l.cover" alt="" />
                <AppIcon v-else name="image" />
              </span>
              <span class="text">
                <b :title="l.title" class="truncate">{{ listingKind(l) || primaryTitle(l.title) }}</b>
                <span v-if="listingKind(l) && primaryTitle(l.title)" class="muted small truncate" :title="l.title">{{ primaryTitle(l.title) }}</span>
                <span v-if="l.location" class="muted small truncate">{{ l.location }}</span>
                <span class="meta small"><bdi v-if="listingPrice(l)" class="price">{{ listingPrice(l) }}</bdi><bdi v-if="l.ref" class="muted">{{ l.ref }}</bdi></span>
              </span>
              <AppIcon name="arrow" small flip />
            </RouterLink>
          </li>
        </ul>
        <EmptyState v-else icon="image" :text="t('studio.social.noMyListings')" data-test="social-no-my-listings" />
      </template>
      </div>
      <StudioNewPostView v-if="chosenId" :key="`new-${chosenId}`" v-model:step="step" />
    </template>
  </section>
</template>

<style scoped>
.shell {
  display: grid;
  grid-template-columns: minmax(0, 64rem);
  gap: 14px;
  align-items: start;
}

.list-pane {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-inline-size: 0;
}

.search {
  position: relative;
  display: block;
}

.search > :deep(svg) {
  position: absolute;
  inset-inline-start: 12px;
  inset-block-start: 50%;
  translate: 0 -50%;
  color: var(--soft);
  pointer-events: none;
}

.search .input {
  padding-inline-start: 38px;
  text-overflow: ellipsis;
}

.item.open {
  border-color: var(--sea);
  background: var(--sea-tint);
}

h2 {
  margin: 0;
  font-size: 16px;
}

.list {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 18rem), 1fr));
  gap: 10px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.item {
  display: flex;
  align-items: center;
  gap: 12px;
  min-block-size: 104px;
  overflow: hidden;
  text-decoration: none;
  color: inherit;
}

.thumb {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 56px;
  block-size: 56px;
  border-radius: 10px;
  overflow: hidden;
  background: var(--bg);
  color: var(--soft);
}

.thumb img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-inline-size: 0;
  line-height: 1.3;
  overflow-wrap: anywhere;
}

.meta { display: flex; flex-wrap: wrap; gap: 4px 8px; align-items: baseline; }
.price { font-weight: 600; color: var(--sea); }
.truncate {
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}
</style>
