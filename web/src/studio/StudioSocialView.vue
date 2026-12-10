<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { createPost, getPosts, POST_FORMATS, type PostFormat, type PostsOverview } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime } from '@/core/format'

/**
 * Studio's Social page (architecture §6.2): approved listings to make a post for, and the posts already made.
 * Posting is manual: staff copy the caption and download the cover.
 */
const { t, locale } = useI18n()
const router = useRouter()

const overview = ref<PostsOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const busyId = ref<string | null>(null)
const formats = ref<PostFormat[]>(['instagram_post'])

async function make(draftId: string) {
  errorKey.value = null
  busyId.value = draftId
  try {
    const post = await createPost(draftId, POST_FORMATS.filter((f) => formats.value.includes(f)))
    await router.push({ name: 'studio-post', params: { id: post.id } })
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    busyId.value = null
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
      <h2>{{ t('studio.social.formats') }}</h2>
      <div class="card formats" data-test="social-formats">
        <label v-for="f in POST_FORMATS" :key="f" class="format">
          <input v-model="formats" type="checkbox" :value="f" :data-test="`social-format-${f}`" />
          <span class="text">
            <b>{{ t(`studio.social.format.${f}`) }}</b>
            <span class="muted small">{{ t(`studio.social.formatHint.${f}`) }}</span>
          </span>
        </label>
      </div>
      <h2>{{ t('studio.social.makeFor') }}</h2>
      <ul v-if="overview.listings.length" class="list" data-test="social-listings">
        <li v-for="l in overview.listings" :key="l.id" class="card item">
          <span class="thumb">
            <img v-if="l.cover" :src="l.cover" alt="" />
            <AppIcon v-else name="image" />
          </span>
          <span class="text">
            <b>{{ l.title }}</b>
            <span class="muted small">{{ formatDateTime(l.approvedAt, locale) }}</span>
          </span>
          <button
            type="button"
            class="btn btn-primary btn-small"
            :disabled="busyId !== null || formats.length === 0"
            :data-test="`social-make-${l.id}`"
            @click="make(l.id)"
          >
            <AppIcon name="image" small />{{ t('studio.social.generate') }}
          </button>
        </li>
      </ul>
      <EmptyState v-else icon="image" :text="t('studio.social.noListings')" data-test="social-no-listings" />

      <template v-if="overview.posts.length">
        <h2>{{ t('studio.social.posts') }}</h2>
        <ul class="list" data-test="social-posts">
          <li v-for="p in overview.posts" :key="p.id">
            <RouterLink :to="{ name: 'studio-post', params: { id: p.id } }" class="card item" :data-test="`post-${p.id}`">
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
          </li>
        </ul>
      </template>
    </template>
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

.formats {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.format {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  cursor: pointer;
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
