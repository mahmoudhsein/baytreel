<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPosts, removePost, type PostSummary, type PostsOverview } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import ConfirmDialog from '@/core/components/ConfirmDialog.vue'
import RowDeleteButton from '@/core/components/RowDeleteButton.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime } from '@/core/format'
import StudioNewPostView from './StudioNewPostView.vue'
import StudioPostView from './StudioPostView.vue'

/**
 * Studio's Social page (architecture §6.2): approved listings to make a post for, and the posts already made.
 * Posting is manual: staff copy the caption and download the cover.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
/** Like Drafts and the Assistant: the list stays and the chosen post, or the new-post form, opens beside it. */
const newFor = computed(() => (route.name === 'studio-post-new' ? String(route.params.draftId) : null))
const openId = computed(() => (route.name === 'studio-post' ? String(route.params.id) : null))

const overview = ref<PostsOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const deleting = ref<PostSummary | null>(null)
const removing = ref(false)

async function remove() {
  const post = deleting.value
  if (!post) return
  errorKey.value = null
  removing.value = true
  try {
    await removePost(post.id)
    if (openId.value === post.id) await router.push({ name: 'studio-social' })
    if (overview.value) overview.value.posts = overview.value.posts.filter((p) => p.id !== post.id)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    deleting.value = null
    removing.value = false
  }
}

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
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="shell" :class="{ 'has-detail': newFor || openId }">
    <p v-if="errorKey" class="error-text" role="alert" data-test="social-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
      <div class="list-pane">
      <h2>{{ t('studio.social.makeFor') }}</h2>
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

      <template v-if="overview.posts.length">
        <h2>{{ t('studio.social.posts') }}</h2>
        <ul class="list" data-test="social-posts">
          <li v-for="p in overview.posts" :key="p.id" class="post-row">
            <div class="listing-row">
              <RouterLink :to="{ name: 'studio-post', params: { id: p.id } }" class="card item" :class="{ open: p.id === openId }" :data-test="`post-${p.id}`">
                <span class="thumb">
                  <img v-if="p.cover" :src="p.cover" alt="" />
                  <AppIcon v-else name="image" />
                </span>
                <span class="text">
                  <b>{{ p.title }}</b>
                  <span class="muted small">{{ formatDateTime(p.createdAt, locale) }}</span>
                </span>
                <span v-if="p.status !== 'ready'" class="badge">{{ t(`studio.social.status.${p.status}`) }}</span>
              </RouterLink>
              <RowDeleteButton
                :label="t('studio.social.delete')"
                :disabled="p.status === 'writing'"
                :data-test="`post-delete-${p.id}`"
                @click="deleting = p"
              />
            </div>
          </li>
        </ul>
      </template>
      </div>
      <StudioNewPostView v-if="newFor" :key="`new-${newFor}`" class="detail" />
      <StudioPostView v-else-if="openId" :key="openId" class="detail" />
      <EmptyState v-else class="pick card" icon="image" plain :text="t('studio.social.pick')" data-test="social-pick" />
    </template>
    <ConfirmDialog
      :open="deleting !== null"
      :title="t('studio.social.deleteTitle')"
      :message="t('studio.social.deleteText')"
      :confirm-label="t('studio.social.delete')"
      :cancel-label="t('studio.social.keep')"
      :busy="removing"
      @confirm="remove"
      @cancel="deleting = null"
    />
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

.listing-row {
  position: relative;
}

.listing-row .item {
  inline-size: 100%;
  padding-inline-end: 56px;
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
