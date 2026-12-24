<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  getPublications,
  getSocialStatus,
  publishPost,
  refreshPublication,
  startSocialConnect,
  uploadShareImage,
  type Publication,
  type SocialAccount,
  type SocialPlatform,
  type SocialStatus,
} from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'

/**
 * Publishes the post to the agency's connected Facebook Pages and Instagram accounts. Nothing is posted until a person picks
 * the pages and confirms; the result (published, or why not) comes back from the platform and shows here.
 */
const props = defineProps<{
  postId: string
  /** The platform the open format is for; null for a story, which isn't published from here. */
  platform: SocialPlatform | null
  caption: string
  /** Draws the post's JPEGs (about 1080 px); null when the browser couldn't read the photos. */
  render: () => Promise<Blob[] | null>
}>()
const { t } = useI18n()

const status = ref<SocialStatus | null>(null)
const publications = ref<Publication[]>([])
const selected = ref<string[]>([])
const errorKey = ref<string | null>(null)
const busy = ref(false)
const confirming = ref(false)

const accounts = computed(() => (status.value?.accounts ?? []).filter((a) => a.platform === props.platform))
const ready = computed(() => accounts.value.filter((a) => !a.needsReconnect))
const chosen = computed(() => ready.value.filter((a) => selected.value.includes(a.id)))
const shown = computed(() => publications.value.filter((p) => p.platform === props.platform))
const label = (a: Pick<SocialAccount, 'name' | 'username'>) => a.name ?? a.username ?? ''

async function load() {
  try {
    status.value = await getSocialStatus()
    publications.value = await getPublications(props.postId)
    errorKey.value = null
    if (selected.value.length === 0 && ready.value.length === 1) selected.value = [ready.value[0]!.id]
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  }
}

async function connect(platform: SocialPlatform) {
  busy.value = true
  errorKey.value = null
  try {
    const { authUrl } = await startSocialConnect(platform, `${window.location.origin}/studio/pages`)
    window.location.assign(authUrl)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
    busy.value = false
  }
}

async function publish() {
  confirming.value = false
  busy.value = true
  errorKey.value = null
  try {
    const images = await props.render()
    if (!images) {
      errorKey.value = 'studio.post.share_blocked'
      return
    }
    const ids: string[] = []
    for (const image of images) ids.push(await uploadShareImage(props.postId, image))
    const targets = chosen.value.map((a) => ({ accountId: a.id, caption: props.caption, imageIds: ids }))
    publications.value = [...(await publishPost(props.postId, targets)), ...publications.value]
    selected.value = []
    startPolling()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

async function refresh(p: Publication) {
  errorKey.value = null
  try {
    const next = await refreshPublication(p.id)
    publications.value = publications.value.map((x) => (x.id === next.id ? next : x))
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
let polls = 0
const open = (p: Publication) => p.status === 'queued' || p.status === 'publishing'
/** The result comes by webhook a few seconds after Publish; look again for a couple of minutes. */
function startPolling() {
  clearTimeout(timer)
  if (!publications.value.some(open) || polls >= 24) return
  timer = setTimeout(async () => {
    polls += 1
    try {
      publications.value = await getPublications(props.postId)
    } catch {
      // Background poll: the next one or the Refresh button shows the state; a failure here isn't news.
    }
    startPolling()
  }, 5000)
}

onMounted(async () => {
  await load()
  startPolling()
})
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <div v-if="platform" class="share" data-test="share-panel">
    <h3 class="heading">{{ t('studio.share.title') }}</h3>
    <template v-if="status">
      <div v-if="accounts.length === 0" class="row">
        <button v-if="status.canConnect" type="button" class="btn" :disabled="busy" data-test="share-connect" @click="connect(platform)">
          <AppIcon name="link" small />{{ t(`studio.share.connect_${platform}`) }}
        </button>
        <p v-else class="muted" data-test="share-unavailable">{{ t('studio.share.unavailable') }}</p>
      </div>
      <ul v-else class="pages">
        <li v-for="a in accounts" :key="a.id" class="page">
          <label v-if="!a.needsReconnect" class="pick">
            <input v-model="selected" type="checkbox" :value="a.id" :disabled="busy" data-test="share-page" />
            <span>{{ label(a) }}</span>
          </label>
          <template v-else>
            <span>{{ label(a) }}</span>
            <button type="button" class="btn" :disabled="busy" data-test="share-reconnect" @click="connect(platform)">
              {{ t('studio.share.reconnect') }}
            </button>
          </template>
        </li>
      </ul>
      <div v-if="accounts.length > 0 && !confirming" class="row">
        <button
          type="button"
          class="btn btn-primary"
          :disabled="busy || chosen.length === 0 || !caption"
          data-test="share-publish"
          @click="confirming = true"
        >
          {{ t('studio.share.publish') }}
        </button>
        <RouterLink :to="{ name: 'studio-pages' }" class="btn" data-test="share-manage">{{ t('studio.share.manage') }}</RouterLink>
      </div>
      <div v-else-if="confirming" class="confirm" role="group" :aria-label="t('studio.share.confirmTitle')" data-test="share-confirm-box">
        <p class="confirm-text">{{ t('studio.share.confirmMessage', { pages: chosen.map(label).join(', ') }) }}</p>
        <div class="row">
          <button type="button" class="btn btn-primary" :disabled="busy" data-test="share-confirm" @click="publish">{{ t('studio.share.confirm') }}</button>
          <button type="button" class="btn" :disabled="busy" data-test="share-cancel" @click="confirming = false">{{ t('studio.share.cancel') }}</button>
        </div>
      </div>
    </template>
    <p v-if="errorKey" class="error-text" role="alert" data-test="share-error">{{ t(errorKey) }}</p>
    <ul v-if="shown.length" class="results" data-test="share-results">
      <li v-for="p in shown" :key="p.id" class="result" :data-state="p.status" data-test="share-result">
        <span class="name">{{ p.accountName }}</span>
        <span class="state">{{ t(`studio.share.state.${p.status}`) }}</span>
        <a v-if="p.publishedUrl" :href="p.publishedUrl" target="_blank" rel="noopener noreferrer" class="btn" data-test="share-open">
          {{ t('studio.share.open') }}
        </a>
        <button v-if="open(p)" type="button" class="btn" data-test="share-refresh" @click="refresh(p)">{{ t('studio.share.refresh') }}</button>
        <p v-if="p.status === 'failed'" class="error-text" role="alert" data-test="share-failed">
          {{ t(`studio.share.error.${p.error ?? 'publish_failed'}`, t('studio.share.error.publish_failed')) }}
          <template v-if="p.errorDetail"> {{ p.errorDetail }}</template>
        </p>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.share {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding-block-start: 12px;
  border-block-start: 1px solid var(--line, #e4dccd);
}

.heading {
  margin: 0;
  font-size: 1rem;
}

.row {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}

.pages,
.results {
  margin: 0;
  padding: 0;
  list-style: none;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.page,
.result {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}

.pick {
  display: inline-flex;
  gap: 8px;
  align-items: center;
}

.name {
  font-weight: 600;
}

.state {
  color: var(--muted, #6b6558);
}

.confirm {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.confirm-text {
  margin: 0;
}

.result .error-text {
  flex-basis: 100%;
  margin: 0;
}
</style>
