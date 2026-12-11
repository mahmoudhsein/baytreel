<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useRoute, RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPost, rewritePost, updatePost, type Post, type PostFormat } from '@/api/studio'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import { formatNumber } from '@/core/format'
import { COVER_SIZES, renderCover, saveAs } from './coverImage'
import { studioFeatures } from './features'

/**
 * A social post for an approved listing (architecture §6.2): the cover in the agency's frame and a caption in
 * English and Arabic. Staff edit, copy and download, then post by hand; nothing is published from here.
 */
const { t, te, locale } = useI18n()
const route = useRoute()
const id = String(route.params.id)

const post = ref<Post | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const busy = ref(false)
const saved = ref(false)
const copied = ref(false)
const language = ref<'en' | 'ar'>('en')
const cover = ref<string | null>(null)
const format = ref<PostFormat>('instagram_post')
const form = reactive({ captionEn: '', captionAr: '', storyEn: '', storyAr: '', facebookEn: '', facebookAr: '' })
type TextKey = keyof typeof form
const textKey = computed<TextKey>(() => {
  const base = format.value === 'instagram_story' ? 'story' : format.value === 'facebook_post' ? 'facebook' : 'caption'
  return `${base}${language.value === 'ar' ? 'Ar' : 'En'}` as TextKey
})

function fill(p: Post) {
  post.value = p
  form.captionEn = p.captionEn ?? ''
  form.captionAr = p.captionAr ?? ''
  form.storyEn = p.storyEn ?? ''
  form.storyAr = p.storyAr ?? ''
  form.facebookEn = p.facebookEn ?? ''
  form.facebookAr = p.facebookAr ?? ''
  if (!p.formats.includes(format.value)) format.value = p.formats[0] ?? 'instagram_post'
  cover.value = p.coverPhotoId
}

const writing = computed(() => post.value?.status === 'writing')
const coverUrl = computed(() => post.value?.photos.find((p) => p.id === cover.value)?.url ?? null)
const agencyName = computed(() => {
  const f = post.value?.frame
  return (language.value === 'ar' ? f?.agencyNameAr : f?.agencyNameEn) ?? f?.agencyNameEn ?? f?.agencyNameAr ?? ''
})
const price = computed(() => {
  const amount = post.value?.frame.priceAmount
  return amount ? `$${formatNumber(amount, locale.value)}` : ''
})
const caption = computed(() => form[textKey.value])
const infoText = computed(() => `${t(`studio.post.format.${format.value}`)} · ${t(`studio.post.sizes.${format.value}`)}`)
const ratio = computed(() => {
  const { width, height } = COVER_SIZES[format.value]
  return `${width} / ${height}`
})
const storyText = computed(() => (language.value === 'ar' ? form.storyAr : form.storyEn))
const writerMessage = computed(() => {
  const code = post.value?.writerError ?? ''
  return te(`studio.draft.${code}`) ? t(`studio.draft.${code}`) : t('studio.post.writerFailed')
})

async function run<T>(work: () => Promise<T>): Promise<T | undefined> {
  errorKey.value = null
  fieldErrors.value = {}
  busy.value = true
  try {
    return await work()
  } catch (e) {
    fieldErrors.value = fieldErrorKeys(e)
    if (Object.keys(fieldErrors.value).length === 0) errorKey.value = errorMessageKey(e)
    return undefined
  } finally {
    busy.value = false
  }
}

async function save() {
  const result = await run(() =>
    updatePost(id, {
      captionEn: form.captionEn || null,
      captionAr: form.captionAr || null,
      storyEn: form.storyEn || null,
      storyAr: form.storyAr || null,
      facebookEn: form.facebookEn || null,
      facebookAr: form.facebookAr || null,
      coverPhotoId: cover.value,
    }),
  )
  if (result) {
    fill(result)
    saved.value = true
  }
}

async function again() {
  const result = await run(() => rewritePost(id))
  if (result) {
    saved.value = false
    post.value = result
    clearTimeout(timer)
    timer = setTimeout(load, 2000)
  }
}

async function copy() {
  try {
    await navigator.clipboard.writeText(caption.value)
    copied.value = true
    setTimeout(() => (copied.value = false), 2000)
  } catch {
    // Clipboard can be blocked; the caption stays on screen to copy by hand.
  }
}

/** The cover with its frame as a picture; the plain photo when the browser can't draw it. */
async function download() {
  if (!coverUrl.value || !post.value) return
  busy.value = true
  try {
    const blob = await renderCover(
      coverUrl.value,
      { name: agencyName.value, price: price.value },
      post.value.frame.primaryColor,
      { format: format.value, text: storyText.value, rtl: language.value === 'ar' },
    )
    if (blob) saveAs(blob, `baytreel-${format.value.replace('_', '-')}.jpg`)
    else saveAs(coverUrl.value, 'baytreel-photo.jpg')
  } finally {
    busy.value = false
  }
}

const shareMessage = ref<'shared' | 'unsupported' | 'blocked' | null>(null)
/** Instagram takes at most ten photos in one post. */
const MAX_SHARED_PHOTOS = 10

/**
 * Shares the pictures and the caption through the phone's share sheet (Instagram, Facebook, WhatsApp…), so staff
 * finish the post in that app. The caption is copied as well because some apps ignore shared text. Nothing is posted
 * from here; browsers without file sharing get the cover as a download and the caption copied.
 */
async function share() {
  if (!coverUrl.value || !post.value) return
  shareMessage.value = null
  busy.value = true
  try {
    const current = post.value
    const others = current.photos.filter((p) => p.id !== cover.value)
    const urls =
      format.value === 'instagram_story'
        ? [coverUrl.value]
        : [coverUrl.value, ...others.map((p) => p.url)].slice(0, MAX_SHARED_PHOTOS)
    const files: File[] = []
    for (const [index, url] of urls.entries()) {
      const blob = await renderCover(
        url,
        { name: agencyName.value, price: price.value },
        current.frame.primaryColor,
        { format: format.value, text: storyText.value, rtl: language.value === 'ar', plain: index > 0 },
      )
      if (!blob) {
        shareMessage.value = 'blocked'
        return
      }
      files.push(new File([blob], `baytreel-${format.value.replace('_', '-')}-${index + 1}.jpg`, { type: 'image/jpeg' }))
    }
    if (caption.value) await copy()
    if (typeof navigator.canShare !== 'function' || !navigator.canShare({ files })) {
      shareMessage.value = 'unsupported'
      saveAs(files[0]!, files[0]!.name)
      return
    }
    try {
      await navigator.share({ files, text: caption.value })
      shareMessage.value = 'shared'
    } catch (e) {
      // Closing the share sheet is not an error.
      if (!(e instanceof DOMException && e.name === 'AbortError')) shareMessage.value = 'unsupported'
    }
  } finally {
    busy.value = false
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
/** The captions are written in the background; check again until they are ready. */
async function load() {
  try {
    const p = await getPost(id)
    if (p.status === 'writing') {
      post.value = p
      timer = setTimeout(load, 2000)
    } else {
      fill(p)
    }
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
}

onMounted(load)
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <section class="post">
    <RouterLink :to="{ name: 'studio-social' }" class="back" data-test="post-back">
      <AppIcon name="back" small flip />{{ t('studio.post.back') }}
    </RouterLink>
    <p v-if="errorKey && !post" class="error-text" role="alert" data-test="post-load-error">{{ t(errorKey) }}</p>
    <p v-else-if="loading" class="muted">…</p>
    <div v-else-if="post" class="split">
      <div class="card stack">
        <div class="head">
        <nav v-if="post.formats.length > 1" class="tabs" role="tablist" data-test="post-formats">
          <button
            v-for="f in post.formats"
            :key="f"
            type="button"
            role="tab"
            class="tab"
            :aria-selected="format === f"
            :data-test="`post-format-${f}`"
            @click="format = f"
          >{{ t(`studio.post.format.${f}`) }}</button>
        </nav>
        <InfoTip class="tools" :text="infoText" data-test="post-info" />
        </div>
        <div class="cover" :style="{ aspectRatio: ratio }" data-test="post-cover">
          <img v-if="coverUrl" :src="coverUrl" alt="" />
          <span v-else class="none"><AppIcon name="image" />{{ t('studio.post.noPhotos') }}</span>
          <p v-if="coverUrl && format === 'instagram_story' && storyText" class="story" :dir="language === 'ar' ? 'rtl' : 'ltr'" data-test="post-story-preview">{{ storyText }}</p>
          <div v-if="coverUrl" class="frame">
            <span>{{ agencyName }}</span>
            <bdi dir="ltr">{{ price }}</bdi>
          </div>
        </div>
        <ul v-if="post.photos.length > 1" class="thumbs" data-test="post-photos">
          <li v-for="p in post.photos" :key="p.id">
            <button
              type="button"
              class="thumb"
              :class="{ on: cover === p.id }"
              :aria-pressed="cover === p.id"
              :disabled="writing"
              data-test="post-photo"
              @click="cover = p.id"
            >
              <img :src="p.url" alt="" />
            </button>
          </li>
        </ul>
        <button v-if="coverUrl" type="button" class="btn" :disabled="busy || writing" data-test="post-download" @click="download">
          <AppIcon name="download" small />{{ t('studio.post.download') }}
        </button>
        <button v-if="coverUrl" type="button" class="btn btn-primary" :disabled="busy || writing" data-test="post-share" @click="share">
          <AppIcon name="share" small />{{ t('studio.post.share') }}
        </button>
        <p v-if="shareMessage" class="muted small" role="status" data-test="post-share-message">{{ t(`studio.post.share_${shareMessage}`) }}</p>
        <p v-else-if="coverUrl" class="muted small">{{ t('studio.post.shareHint') }}</p>
        <template v-if="studioFeatures.reels">
          <RouterLink v-if="coverUrl && !writing" :to="{ name: 'studio-reel', params: { id } }" class="btn" data-test="post-reel">
            <AppIcon name="image" small />{{ t('studio.post.reel') }}
          </RouterLink>
          <template v-else>
            <button type="button" class="btn" disabled data-test="post-reel-disabled">
              <AppIcon name="image" small />{{ t('studio.post.reel') }}
            </button>
            <p v-if="!coverUrl" class="muted" data-test="post-reel-hint">{{ t('studio.post.reelNeedsPhotos') }}</p>
          </template>
        </template>
      </div>

      <div class="card stack">
        <p v-if="writing" class="banner banner-sea" data-test="post-writing">
          <AppIcon name="clock" />{{ t('studio.post.writing') }}
        </p>
        <template v-else>
          <p v-if="post.writerFailed" class="banner" data-test="post-writer-failed">
            <AppIcon name="alert" />{{ writerMessage }}
          </p>
          <details v-if="post.writerDetail" class="muted small" data-test="post-writer-detail">
            <summary>{{ t('studio.draft.details') }}</summary>
            <bdi dir="ltr">{{ post.writerDetail }}</bdi>
          </details>
          <div class="head">
            <nav class="tabs" role="tablist">
              <button type="button" role="tab" class="tab" :aria-selected="language === 'en'" data-test="post-lang-en" @click="language = 'en'">{{ t('studio.draft.english') }}</button>
              <button type="button" role="tab" class="tab" :aria-selected="language === 'ar'" data-test="post-lang-ar" @click="language = 'ar'">{{ t('studio.draft.arabic') }}</button>
            </nav>
            <span class="tools">
              <button
                type="button"
                class="icon-btn"
                :disabled="busy"
                :aria-label="t('studio.post.again')"
                :title="t('studio.post.again')"
                data-test="post-again"
                @click="again"
              >
                <AppIcon name="refresh" small />
              </button>
              <button
                type="button"
                class="icon-btn"
                :class="{ done: copied }"
                :disabled="busy || !caption"
                :aria-label="copied ? t('studio.drafts.copied') : t('studio.post.copy')"
                :title="copied ? t('studio.drafts.copied') : t('studio.post.copy')"
                data-test="post-copy"
                @click="copy"
              >
                <AppIcon :name="copied ? 'check' : 'copy'" small />
              </button>
            </span>
          </div>
          <div class="field">
            <label for="caption">{{ format === 'instagram_story' ? t('studio.post.story') : t('studio.post.caption') }}</label>
            <textarea
              id="caption"
              v-model="form[textKey]"
              class="input caption"
              :class="{ short: format === 'instagram_story' }"
              :dir="language === 'ar' ? 'rtl' : 'ltr'"
              :disabled="busy"
              :data-test="`post-text-${format}-${language}`"
            ></textarea>
            <p v-if="fieldErrors[textKey]" class="error-text">{{ t(fieldErrors[textKey] ?? '') }}</p>
          </div>
          <p v-if="errorKey" class="error-text" role="alert" data-test="post-error">{{ t(errorKey) }}</p>
          <p v-if="saved && !errorKey" class="notice" data-test="post-saved">{{ t('studio.draft.saved') }}</p>
          <div class="actions">
            <span class="grow"></span>
            <button type="button" class="btn btn-primary" :disabled="busy" data-test="post-save" @click="save">
              {{ t('studio.draft.save') }}
            </button>
          </div>
        </template>
      </div>
    </div>
  </section>
</template>

<style scoped>
.post {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.back {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: var(--sea);
  text-decoration: none;
}

.split {
  display: grid;
  gap: 14px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 22rem), 1fr));
  align-items: start;
}

.cover {
  position: relative;
  border-radius: 12px;
  overflow: hidden;
  background: var(--bg);
}

.cover img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.none {
  display: grid;
  place-items: center;
  gap: 6px;
  block-size: 100%;
  color: var(--soft);
}

.frame {
  position: absolute;
  inset-inline: 0;
  inset-block-end: 0;
  display: flex;
  justify-content: space-between;
  gap: 12px;
  padding: 12px 16px;
  background: color-mix(in srgb, var(--sea) 92%, transparent);
  color: #fff;
  font-weight: 600;
}

.thumbs {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.thumb {
  inline-size: 56px;
  block-size: 56px;
  padding: 0;
  border: 2px solid transparent;
  border-radius: 8px;
  overflow: hidden;
  cursor: pointer;
}

.thumb.on {
  border-color: var(--sea);
}

.thumb img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.caption {
  min-block-size: 14rem;
}

.head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.head :deep(.tip) {
  inset-inline-start: auto;
  inset-inline-end: -4px;
  transform: none !important;
}

.tools {
  display: inline-flex;
  gap: 4px;
  margin-inline-start: auto;
}

.icon-btn {
  display: grid;
  place-items: center;
  inline-size: 36px;
  block-size: 36px;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: transparent;
  color: var(--soft);
  cursor: pointer;
  transition:
    background 0.15s,
    color 0.15s;
}

.icon-btn:hover:not(:disabled),
.icon-btn:focus-visible {
  background: var(--sea-tint);
  color: var(--sea);
}

.icon-btn.done {
  color: var(--ok);
}

.icon-btn:disabled {
  opacity: 0.4;
  cursor: not-allowed;
}

.caption.short {
  min-block-size: 7rem;
}

.story {
  position: absolute;
  inset-inline: 0;
  inset-block-end: 3.2rem;
  margin: 0;
  padding: 0 1rem;
  text-align: center;
  white-space: pre-line;
  color: #fff;
  font-weight: 700;
  font-size: 1.1rem;
  text-shadow: 0 1px 6px rgb(0 0 0 / 0.7);
}
</style>
