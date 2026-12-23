<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPostListings, getPosts, type PostableSyncedListing, type PostsOverview } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime } from '@/core/format'
import StudioNewPostView from './StudioNewPostView.vue'

/**
 * Studio's Social page (architecture §6.2): approved listings to make a post for. Posts already made are on the Recent posts page.
 * Posting is manual: staff copy the caption and download the cover.
 */
const { t, locale } = useI18n()
const route = useRoute()
/** Like Drafts and the Assistant: the list stays and the new-post form opens beside it. */
const newFor = computed(() => (route.name === 'studio-post-new' ? String(route.params.draftId) : null))
const newForListing = computed(() => (route.name === 'studio-post-new-listing' ? String(route.params.listingId) : null))

/** Drafts that were approved, or the agency's own listings (only those with photos). */
const source = ref<'drafts' | 'listings'>(route.name === 'studio-post-new-listing' ? 'listings' : 'drafts')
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
  <section class="shell" :class="{ 'has-detail': newFor || newForListing }">
    <p v-if="errorKey" class="error-text" role="alert" data-test="social-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
      <div class="list-pane">
      <h2>{{ t('studio.social.makeFor') }}</h2>
      <div class="tabs tabs-segmented" role="tablist" data-test="social-source">
        <button
          v-for="name in ['drafts', 'listings'] as const"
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
        <ul v-if="overview.listings.length" class="list" data-test="social-listings">
          <li v-for="l in overview.listings" :key="l.id">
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
                <b>{{ l.title }}</b>
                <span class="muted small">{{ formatDateTime(l.approvedAt, locale) }}</span>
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
                <b>{{ l.title }}</b>
                <span class="muted small">
                  <bdi v-if="l.ref">{{ l.ref }}</bdi><template v-if="l.ref && l.location"> · </template>{{ l.location }}
                </span>
              </span>
              <AppIcon name="arrow" small flip />
            </RouterLink>
          </li>
        </ul>
        <EmptyState v-else icon="image" :text="t('studio.social.noMyListings')" data-test="social-no-my-listings" />
      </template>
      </div>
      <StudioNewPostView v-if="newFor || newForListing" :key="`new-${newFor ?? newForListing}`" class="detail" />
      <EmptyState v-else class="pick card" icon="image" plain :text="t('studio.social.pick')" data-test="social-pick" />
    </template>
  </section>
</template>

<style scoped>
.shell {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 14px;
  align-items: start;
}

/* On a phone one pane at a time: the list, or the open post. */
.shell.has-detail .list-pane {
  display: none;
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

.pick {
  display: none;
  align-self: stretch;
}

.item.open {
  border-color: var(--sea);
  background: var(--sea-tint);
}

@media (min-width: 820px) {
  .shell {
    grid-template-columns: 340px minmax(0, 1fr);
  }

  .shell.has-detail .list-pane,
  .pick {
    display: flex;
  }

  .shell > :deep(.detail .back),
  .shell > .detail :deep(.back) {
    display: none;
  }
}

h2 {
  margin: 0;
  font-size: 16px;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.item {
  display: flex;
  align-items: center;
  gap: 12px;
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
  overflow-wrap: anywhere;
}
</style>
