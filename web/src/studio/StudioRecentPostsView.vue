<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPosts, removePost, type PostSummary } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import ConfirmDialog from '@/core/components/ConfirmDialog.vue'
import RowDeleteButton from '@/core/components/RowDeleteButton.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime } from '@/core/format'
import StudioPostView from './StudioPostView.vue'

/**
 * Studio's Recent posts page: the history of the posts made. Like Drafts, the list stays and the chosen post opens
 * beside it with a preview, editing and current publication state.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const openId = computed(() => (route.name === 'studio-post' ? String(route.params.id) : null))

const posts = ref<PostSummary[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)
const deleting = ref<PostSummary | null>(null)
const removing = ref(false)

/** The platforms a post was made for: Instagram once, even when it has both a post and a story. */
function platforms(p: PostSummary): string[] {
  const names = p.formats.map((f) => (f === 'facebook_post' ? 'facebook' : 'instagram'))
  return [...new Set(names)].map((n) => t(`studio.recent.platform.${n}`))
}
const languages = (p: PostSummary) => p.languages.map((l) => t(`language.${l}`)).join(' · ')
const publicationLabels = (p: PostSummary) => {
  const platforms = (['instagram', 'facebook'] as const).filter(platform => p.formats.includes(platform === 'instagram' ? 'instagram_post' : 'facebook_post'))
  return platforms.map(platform => ({ platform, state: p.publications?.find(x => x.platform === platform)?.status ?? 'draft' }))
}

async function remove() {
  const post = deleting.value
  if (!post) return
  errorKey.value = null
  removing.value = true
  try {
    await removePost(post.id)
    if (openId.value === post.id) await router.push({ name: 'studio-recent' })
    posts.value = posts.value.filter((p) => p.id !== post.id)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    deleting.value = null
    removing.value = false
  }
}

/** Reload the list when another post opens, so a new post shows up on the left. */
async function refresh() {
  try {
    posts.value = (await getPosts()).posts
  } catch {
    // Background read; the open page shows its own errors.
  }
}
watch(() => route.fullPath, () => void refresh())

onMounted(async () => {
  try {
    posts.value = (await getPosts()).posts
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="shell" :class="{ 'has-detail': openId }">
    <p v-if="errorKey" class="error-text" role="alert" data-test="recent-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else>
      <div class="list-pane">
        <ul v-if="posts.length" class="list" data-test="recent-posts">
          <li v-for="p in posts" :key="p.id" class="listing-row">
            <RouterLink :to="{ name: 'studio-post', params: { id: p.id } }" class="card item" :class="{ open: p.id === openId }" :data-test="`post-${p.id}`">
              <span class="thumb">
                <img v-if="p.cover" :src="p.cover" alt="" />
                <AppIcon v-else name="image" />
              </span>
              <span class="text">
                <b>{{ p.title }}</b>
                <span class="muted small">{{ platforms(p).join(' · ') }}<template v-if="p.languages.length"> · {{ languages(p) }}</template></span>
                <span class="muted small">{{ formatDateTime(p.createdAt, locale) }}</span>
                <span v-if="p.status === 'ready'" class="publication-states">
                  <span v-for="item in publicationLabels(p)" :key="item.platform" class="pub-state" :class="item.state" data-test="recent-publication-state">{{ t(`studio.share.platform.${item.platform}`) }} · {{ t(`studio.share.state.${item.state}`) }}</span>
                  <span v-if="p.formats.includes('instagram_story')" class="pub-state">{{ t('studio.recent.storyReady') }}</span>
                </span>
              </span>
              <span v-if="p.status !== 'ready'" class="badge">{{ t(`studio.social.status.${p.status}`) }}</span>
            </RouterLink>
            <RowDeleteButton
              :label="t('studio.social.delete')"
              :disabled="p.status === 'writing'"
              :data-test="`post-delete-${p.id}`"
              @click="deleting = p"
            />
          </li>
        </ul>
        <EmptyState v-else icon="image" :text="t('studio.recent.empty')" data-test="recent-empty" />
      </div>
      <StudioPostView v-if="openId" :key="openId" :post-id="openId" class="detail" @publication-changed="refresh" @post-changed="refresh" />
      <EmptyState v-else class="pick card" icon="image" plain :text="t('studio.social.pick')" data-test="recent-pick" />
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
  .shell:not(.has-detail) {
    grid-template-columns: minmax(250px, 320px) minmax(0, 1fr);
  }
  .pick { display: flex; }
}

/* Keep the preview wide enough for two columns; on narrower desktops the back link returns to the history. */
@media (min-width: 1160px) {
  .shell.has-detail { grid-template-columns: minmax(240px, 27%) minmax(0, 1fr); }
  .shell.has-detail .list-pane { display: flex; }
  .shell > .detail :deep(.back) { display: none; }
}
.publication-states { display: flex; flex-wrap: wrap; gap: 4px; margin-block-start: 4px; }
.pub-state { border-radius: 6px; padding: 2px 5px; background: var(--bg); font-size: 11px; font-weight: 600; }
.pub-state.published { color: var(--sea); background: var(--sea-tint); }
.pub-state.failed { color: #b42318; }


.listing-row {
  position: relative;
}

.listing-row .item {
  inline-size: 100%;
  padding-inline-end: 56px;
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
.text b { display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
</style>
