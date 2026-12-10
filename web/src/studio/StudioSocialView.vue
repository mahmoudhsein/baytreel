<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPosts, removePost, type PostSummary, type PostsOverview } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import ConfirmDialog from '@/core/components/ConfirmDialog.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime } from '@/core/format'

/**
 * Studio's Social page (architecture §6.2): approved listings to make a post for, and the posts already made.
 * Posting is manual: staff copy the caption and download the cover.
 */
const { t, locale } = useI18n()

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
    if (overview.value) overview.value.posts = overview.value.posts.filter((p) => p.id !== post.id)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    deleting.value = null
    removing.value = false
  }
}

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
  <section class="social">
    <p v-if="errorKey" class="error" role="alert" data-test="social-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
      <h2>{{ t('studio.social.makeFor') }}</h2>
      <ul v-if="overview.listings.length" class="list" data-test="social-listings">
        <li v-for="l in overview.listings" :key="l.id">
          <RouterLink
            :to="{ name: 'studio-post-new', params: { draftId: l.id } }"
            class="card item"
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
            <div class="row">
              <RouterLink :to="{ name: 'studio-post', params: { id: p.id } }" class="card item grow" :data-test="`post-${p.id}`">
                <span class="thumb">
                  <img v-if="p.cover" :src="p.cover" alt="" />
                  <AppIcon v-else name="image" />
                </span>
                <span class="text">
                  <b>{{ p.title }}</b>
                  <span class="muted small">{{ formatDateTime(p.createdAt, locale) }}</span>
                </span>
                <span class="badge">{{ t(`studio.social.status.${p.status}`) }}</span>
              </RouterLink>
              <button
                type="button"
                class="btn btn-icon"
                :disabled="p.status === 'writing'"
                :aria-label="t('studio.social.delete')"
                :data-test="`post-delete-${p.id}`"
                @click="deleting = p"
              >
                <AppIcon name="trash" small />
              </button>
            </div>
          </li>
        </ul>
      </template>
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
.social {
  display: flex;
  flex-direction: column;
  gap: 14px;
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

.row {
  display: flex;
  align-items: stretch;
  gap: 8px;
}

.btn-icon {
  align-self: stretch;
  padding-inline: 14px;
}

.grow {
  flex: 1;
  min-inline-size: 0;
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
