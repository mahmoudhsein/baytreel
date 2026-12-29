<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  getPublications, getSocialStatus, publishPost, refreshPublication, uploadShareImage,
  type Publication, type SocialAccount, type SocialPlatform, type SocialStatus,
} from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'

/** Share is one explicit action. Its destination and status are visible before and after pressing it. */
const props = defineProps<{
  postId: string
  platform: SocialPlatform | null
  caption: string
  render: () => Promise<Blob[] | null>
}>()
const emit = defineEmits<{ publicationChanged: [] }>()
const { t, te } = useI18n()
const router = useRouter()

const status = ref<SocialStatus | null>(null)
const publications = ref<Publication[]>([])
const attempt = ref<string[]>([])
const errorKey = ref<string | null>(null)
const failureDetail = ref<string | null>(null)
const busy = ref(false)
const refreshing = ref(false)
const loaded = ref(false)
const active = (p: Publication) => p.status === 'queued' || p.status === 'publishing'
const accounts = computed(() => (status.value?.accounts ?? []).filter(a => a.platform === props.platform))
const shown = computed(() => publications.value.filter(p => p.platform === props.platform))
const label = (a: Pick<SocialAccount, 'name' | 'username'>) => a.name ?? a.username ?? ''
const eligible = computed(() => accounts.value.filter(a => !a.needsReconnect))
const ready = computed(() => eligible.value.filter(a => !shown.value.some(p => p.accountId === a.id && (active(p) || p.status === 'published'))))
const pending = computed(() => shown.value.filter(active))
const sharing = computed(() => busy.value || pending.value.length > 0)
const latest = computed(() => {
  const seen = new Set<string>()
  return [...shown.value].sort((a, b) => b.createdAt.localeCompare(a.createdAt) || b.id.localeCompare(a.id)).filter(p => {
    const key = p.accountId ?? p.accountName ?? p.id
    if (seen.has(key)) return false
    seen.add(key)
    return true
  })
})
const opened = computed(() => latest.value.filter(p => p.status === 'published' && p.publishedUrl))
const platformState = computed(() => {
  if (pending.value.length) return 'publishing'
  if (!latest.value.length) return 'draft'
  if (latest.value.some(p => p.status === 'failed' || p.status === 'cancelled')) return 'failed'
  return 'published'
})
const noDestination = computed(() => eligible.value.length === 0)
const complete = computed(() => ready.value.length === 0 && !noDestination.value)

async function load() {
  if (!props.platform) return
  errorKey.value = null
  loaded.value = false
  try {
    const [connection, results] = await Promise.all([getSocialStatus(), getPublications(props.postId)])
    status.value = connection
    publications.value = results
    loaded.value = true
    polls = 0
    startPolling()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  }
}

async function press() {
  if (!loaded.value || !props.platform || sharing.value || complete.value) return
  if (noDestination.value) {
    await router.push({ name: 'settings-social' })
    return
  }
  if (!props.caption.trim() || !ready.value.length) return
  busy.value = true
  errorKey.value = null
  failureDetail.value = null
  // Capture the destination and caption at the moment staff press Share.
  const targets = ready.value.map(a => ({ accountId: a.id, caption: props.caption }))
  try {
    const images = await props.render()
    if (!images?.length) {
      errorKey.value = 'studio.post.share_blocked'
      return
    }
    const ids: string[] = []
    for (const image of images) ids.push(await uploadShareImage(props.postId, image))
    const made = await publishPost(props.postId, targets.map(target => ({ ...target, imageIds: ids })))
    attempt.value = made.map(p => p.id)
    publications.value = [...made, ...publications.value]
    emit('publicationChanged')
    polls = 0
    startPolling()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
let polls = 0
let disposed = false
function showFailure() {
  const failed = publications.value.find(p => attempt.value.includes(p.id) && (p.status === 'failed' || p.status === 'cancelled'))
  if (!failed) return
  const key = `studio.share.error.${failed.error ?? (failed.status === 'cancelled' ? 'cancelled' : 'publish_failed')}`
  errorKey.value = te(key) ? key : 'studio.share.error.publish_failed'
  failureDetail.value = failed.errorDetail ?? null
}

function startPolling() {
  clearTimeout(timer)
  if (disposed || !pending.value.length || polls >= 24) {
    showFailure()
    return
  }
  timer = setTimeout(async () => {
    polls += 1
    try {
      const results = await getPublications(props.postId)
      if (disposed) return
      const changed = JSON.stringify(results) !== JSON.stringify(publications.value)
      publications.value = results
      if (changed) emit('publicationChanged')
    } catch {
      // The next poll or explicit refresh can recover.
    }
    startPolling()
  }, 5000)
}

async function refresh() {
  if (refreshing.value || busy.value) return
  refreshing.value = true
  clearTimeout(timer)
  errorKey.value = null
  failureDetail.value = null
  try {
    for (const publication of pending.value.filter(p => p.status === 'publishing')) await refreshPublication(publication.id)
    publications.value = await getPublications(props.postId)
    emit('publicationChanged')
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    refreshing.value = false
    polls = 0
    startPolling()
  }
}

onMounted(load)
onBeforeUnmount(() => { disposed = true; clearTimeout(timer) })
</script>

<template>
  <div v-if="platform" class="share" data-test="share-panel">
    <template v-if="loaded && status">
      <div class="status-line">
        <span class="muted small">{{ t(`studio.share.platform.${platform}`) }}</span>
        <span class="state" :class="platformState" data-test="share-state">{{ t(`studio.share.state.${platformState}`) }}</span>
      </div>
      <p v-if="ready.length" class="muted small destination">{{ t('studio.share.destination', { pages: ready.map(label).join(', ') }) }}</p>
      <p v-if="!status.canConnect && accounts.length === 0 && !opened.length" class="error-text" role="alert" data-test="share-unavailable">
        {{ t('studio.share.unavailable') }}
      </p>
      <div v-else class="row">
        <button
          v-if="!complete || sharing"
          type="button"
          class="btn btn-primary"
          :disabled="sharing || refreshing || (!caption.trim() && !noDestination)"
          data-test="share-publish"
          @click="press"
        >
          <AppIcon name="share" small />{{ sharing ? t('studio.share.sharing') : noDestination ? t('studio.share.connect') : t('studio.share.publish') }}
        </button>
        <button v-if="pending.length" type="button" class="btn" :disabled="refreshing || busy" data-test="share-refresh" @click="refresh">{{ t('studio.share.refresh') }}</button>
        <a
          v-for="p in opened"
          :key="p.id"
          :href="p.publishedUrl ?? undefined"
          :title="p.accountName ?? undefined"
          target="_blank"
          rel="noopener noreferrer"
          class="btn"
          data-test="share-open"
        >
          {{ t('studio.share.open') }}
        </a>
      </div>
    </template>
    <p v-if="errorKey" class="error-text" role="alert" data-test="share-error">
      {{ t(errorKey) }}<template v-if="failureDetail"> {{ failureDetail }}</template>
    </p>
    <button v-if="!loaded && errorKey" type="button" class="btn" @click="load">{{ t('studio.share.refresh') }}</button>
  </div>
</template>

<style scoped>
.share { display: flex; flex-direction: column; gap: 10px; border-block-start: 1px solid var(--line); padding-block-start: 12px; }
.row, .status-line { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.destination { margin: 0; overflow-wrap: anywhere; }
.state { border-radius: 999px; padding: 2px 9px; background: var(--bg); font-size: 12px; font-weight: 600; }
.state.published { background: var(--sea-tint); color: var(--sea); }
.state.failed { color: #b42318; }
</style>
