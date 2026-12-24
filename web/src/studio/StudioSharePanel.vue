<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  getPublications,
  getSocialStatus,
  publishPost,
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
 * One Share button: after a confirmation the post goes to every connected page of the open format's platform. The button reads
 * "Sharing…" until the platform answers, then "Share" again, with Open links to what went out; a failure shows only for the
 * share just made. Without a connected page the button starts the connect flow instead.
 */
const props = defineProps<{
  postId: string
  /** The platform the open format is for; null for a story, which isn't shared from here. */
  platform: SocialPlatform | null
  caption: string
  /** Draws the post's JPEGs (about 1080 px); null when the browser couldn't read the photos. */
  render: () => Promise<Blob[] | null>
}>()
const { t } = useI18n()

const status = ref<SocialStatus | null>(null)
const publications = ref<Publication[]>([])
/** The publications made by this visit's own Share presses; only these can show a failure. */
const attempt = ref<string[]>([])
const errorKey = ref<string | null>(null)
const failureDetail = ref<string | null>(null)
const busy = ref(false)
const waiting = ref(false)
const confirming = ref(false)

const accounts = computed(() => (status.value?.accounts ?? []).filter((a) => a.platform === props.platform))
const ready = computed(() => accounts.value.filter((a) => !a.needsReconnect))
const shown = computed(() => publications.value.filter((p) => p.platform === props.platform))
const sharing = computed(() => busy.value || waiting.value)
/** The latest published post per page, so staff can open what went out. */
const opened = computed(() => {
  const seen = new Set<string>()
  return shown.value.filter((p) => {
    if (!p.publishedUrl || p.status !== 'published' || seen.has(p.accountName ?? p.id)) return false
    seen.add(p.accountName ?? p.id)
    return true
  })
})
const label = (a: Pick<SocialAccount, 'name' | 'username'>) => a.name ?? a.username ?? ''

async function load() {
  try {
    status.value = await getSocialStatus()
    publications.value = await getPublications(props.postId)
    errorKey.value = null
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

/** The button: asks first when a page is ready, otherwise sends staff to connect one. */
function press() {
  if (!props.platform) return
  errorKey.value = null
  failureDetail.value = null
  if (ready.value.length > 0) confirming.value = true
  else void connect(props.platform)
}

async function share() {
  confirming.value = false
  busy.value = true
  errorKey.value = null
  failureDetail.value = null
  try {
    const images = await props.render()
    if (!images) {
      errorKey.value = 'studio.post.share_blocked'
      return
    }
    const ids: string[] = []
    for (const image of images) ids.push(await uploadShareImage(props.postId, image))
    const targets = ready.value.map((a) => ({ accountId: a.id, caption: props.caption, imageIds: ids }))
    const made = await publishPost(props.postId, targets)
    attempt.value = made.map((p) => p.id)
    publications.value = [...made, ...publications.value]
    startPolling()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
let polls = 0
const open = (p: Publication) => p.status === 'queued' || p.status === 'publishing'

/** Shows the first failure of the share just made, in a few words. */
function showFailure() {
  const failed = publications.value.find((p) => attempt.value.includes(p.id) && p.status === 'failed')
  if (!failed) return
  errorKey.value = `studio.share.error.${failed.error ?? 'publish_failed'}`
  failureDetail.value = failed.errorDetail ?? null
}

/** The result comes by webhook a few seconds after Share; look again for a couple of minutes. */
function startPolling() {
  clearTimeout(timer)
  const pending = publications.value.some((p) => attempt.value.includes(p.id) && open(p))
  if (!pending || polls >= 24) {
    waiting.value = false
    showFailure()
    return
  }
  waiting.value = true
  timer = setTimeout(async () => {
    polls += 1
    try {
      publications.value = await getPublications(props.postId)
    } catch {
      // Background poll: the next one shows the state; a failure here isn't news.
    }
    startPolling()
  }, 5000)
}

onMounted(load)
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <div v-if="platform" class="share" data-test="share-panel">
    <template v-if="status">
    <p v-if="!status.canConnect && accounts.length === 0" class="error-text" role="alert" data-test="share-unavailable">
      {{ t('studio.share.unavailable') }}
    </p>
    <div v-else-if="confirming" class="confirm" role="group" :aria-label="t('studio.share.confirmTitle')" data-test="share-confirm-box">
      <p class="confirm-text">{{ t('studio.share.confirmMessage', { pages: ready.map(label).join(', ') }) }}</p>
      <div class="row">
        <button type="button" class="btn btn-primary" :disabled="busy" data-test="share-confirm" @click="share">{{ t('studio.share.confirm') }}</button>
        <button type="button" class="btn" :disabled="busy" data-test="share-cancel" @click="confirming = false">{{ t('studio.share.cancel') }}</button>
      </div>
    </div>
    <div v-else class="row">
      <button type="button" class="btn btn-primary" :disabled="sharing || !caption" data-test="share-publish" @click="press">
        <AppIcon name="share" small />{{ sharing ? t('studio.share.sharing') : t('studio.share.publish') }}
      </button>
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
  </div>
</template>

<style scoped>
.share {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.row {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}

.confirm {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.confirm-text {
  margin: 0;
}
</style>
