<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useRoute, RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPost, POST_FORMATS, type Post, type PostFormat } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatNumber } from '@/core/format'
import { COVER_SIZES, renderCover, saveAs } from './coverImage'
import { studioFeatures } from './features'
import StudioSharePanel from './StudioSharePanel.vue'

/**
 * A social post for an approved listing (architecture §6.2): the cover in the agency's frame and a caption in
 * English and Arabic, as the user chose and edited them on the options page. Staff copy or share, then post by hand;
 * nothing is published from here.
 */
const { t, locale } = useI18n()
const route = useRoute()
/** Opened inside the New post page, the post, languages and platforms come as props and there is no back link. */
const props = defineProps<{ postId?: string; pickedLanguages?: string[]; pickedFormats?: string[]; embedded?: boolean }>()
const id = props.postId ?? String(route.params.id)

const post = ref<Post | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const busy = ref(false)
const copied = ref(false)
/** The languages picked before generating (`?lang=en,ar`); both when the link carries none. */
const languages = computed<('en' | 'ar')[]>(() => {
  const raw = props.pickedLanguages ?? String(route.query.lang ?? '').split(',')
  const picked = raw.filter((l): l is 'en' | 'ar' => l === 'en' || l === 'ar')
  return picked.length ? picked : ['en', 'ar']
})
const language = ref<'en' | 'ar'>(languages.value[0]!)
/** The platforms picked before generating (`?formats=…`); all the post has when the link carries none. */
const picked = computed(() => props.pickedFormats ?? String(route.query.formats ?? '').split(','))
const formats = computed<PostFormat[]>(() => {
  const all = post.value?.formats ?? []
  const chosen = POST_FORMATS.filter((f) => all.includes(f) && picked.value.includes(f))
  return chosen.length ? chosen : all
})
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
  if (!formats.value.includes(format.value)) format.value = formats.value[0] ?? 'instagram_post'
  form.captionEn = p.captionEn ?? ''
  form.captionAr = p.captionAr ?? ''
  form.storyEn = p.storyEn ?? ''
  form.storyAr = p.storyAr ?? ''
  form.facebookEn = p.facebookEn ?? ''
  form.facebookAr = p.facebookAr ?? ''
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
const ratio = computed(() => {
  const { width, height } = COVER_SIZES[format.value]
  return `${width} / ${height}`
})
const storyText = computed(() => (language.value === 'ar' ? form.storyAr : form.storyEn))

async function copy() {
  try {
    await navigator.clipboard.writeText(caption.value)
    copied.value = true
    setTimeout(() => (copied.value = false), 2000)
  } catch {
    // Clipboard can be blocked; the caption stays on screen to copy by hand.
  }
}

const shareMessage = ref<'shared' | 'unsupported' | 'blocked' | null>(null)
/** Instagram takes at most ten photos in one post. */
const MAX_SHARED_PHOTOS = 10

/**
 * Draws the post's pictures as JPEGs (the cover in the agency's frame, then the other photos plain), about 1080 px wide, so each stays
 * under Facebook's 4 MB limit. Null when the browser can't read a photo into a canvas.
 */
async function renderImages(): Promise<Blob[] | null> {
  if (!coverUrl.value || !post.value) return null
  const current = post.value
  const others = current.photos.filter((p) => p.id !== cover.value)
  const urls =
    format.value === 'instagram_story'
      ? [coverUrl.value]
      : [coverUrl.value, ...others.map((p) => p.url)].slice(0, MAX_SHARED_PHOTOS)
  const blobs: Blob[] = []
  for (const [index, url] of urls.entries()) {
    const blob = await renderCover(
      url,
      { name: agencyName.value, price: price.value },
      current.frame.primaryColor,
      { format: format.value, text: storyText.value, rtl: language.value === 'ar', plain: index > 0 },
    )
    if (!blob) return null
    blobs.push(blob)
  }
  return blobs
}

const sharePlatform = computed<'facebook' | 'instagram' | null>(() =>
  format.value === 'facebook_post' ? 'facebook' : format.value === 'instagram_post' ? 'instagram' : null,
)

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
    const blobs = await renderImages()
    if (!blobs) {
      shareMessage.value = 'blocked'
      return
    }
    const files = blobs.map(
      (blob, index) => new File([blob], `baytreel-${format.value.replace('_', '-')}-${index + 1}.jpg`, { type: 'image/jpeg' }),
    )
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
    <RouterLink v-if="!embedded" :to="{ name: 'studio-recent' }" class="back" data-test="post-back">
      <AppIcon name="back" small flip />{{ t('studio.post.back') }}
    </RouterLink>
    <p v-if="errorKey && !post" class="error-text" role="alert" data-test="post-load-error">{{ t(errorKey) }}</p>
    <p v-else-if="loading" class="muted">…</p>
    <div v-else-if="post" class="card stack preview">
      <p v-if="writing" class="banner banner-sea" data-test="post-writing">
        <AppIcon name="clock" />{{ t('studio.post.writing') }}
      </p>
      <div v-if="formats.length > 1 || languages.length > 1" class="tab-row">
      <nav v-if="formats.length > 1" class="tabs" role="tablist" data-test="post-formats">
        <button
          v-for="f in formats"
          :key="f"
          type="button"
          role="tab"
          class="tab"
          :aria-selected="format === f"
          :data-test="`post-format-${f}`"
          @click="format = f"
        >{{ t(`studio.post.format.${f}`) }}</button>
      </nav>
      <nav v-if="languages.length > 1" class="tabs lang-tabs" role="tablist" data-test="post-languages">
        <button v-if="languages.includes('en')" type="button" role="tab" class="tab" :aria-selected="language === 'en'" data-test="post-lang-en" @click="language = 'en'">{{ t('studio.draft.english') }}</button>
        <button v-if="languages.includes('ar')" type="button" role="tab" class="tab" :aria-selected="language === 'ar'" data-test="post-lang-ar" @click="language = 'ar'">{{ t('studio.draft.arabic') }}</button>
      </nav>
      </div>
      <div class="cols">
      <div class="media">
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
      </div>
      <div class="side">
      <div v-if="format !== 'instagram_story'" class="text" data-test="post-caption">
        <p class="caption-text" :dir="language === 'ar' ? 'rtl' : 'ltr'">{{ caption }}</p>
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
      </div>
      <p v-if="errorKey" class="error-text" role="alert" data-test="post-error">{{ t(errorKey) }}</p>
      <button v-if="coverUrl" type="button" class="btn btn-primary" :disabled="busy || writing" data-test="post-share" @click="share">
        <AppIcon name="share" small />{{ t('studio.post.share') }}
      </button>
      <p v-if="shareMessage" class="muted small" role="status" data-test="post-share-message">{{ t(`studio.post.share_${shareMessage}`) }}</p>
      <StudioSharePanel
        v-if="coverUrl && !writing"
        :key="`${format}`"
        :post-id="id"
        :platform="sharePlatform"
        :caption="caption"
        :render="renderImages"
      />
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
      </div>
    </div>
  </section>
</template>

<style scoped>
.tab-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 16px;
}

.lang-tabs {
  margin-inline-start: auto;
}

.post {
  container: post / inline-size;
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

.preview {
  max-inline-size: 30rem;
}

.cols {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.media,
.side {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-inline-size: 0;
}

.side .btn {
  align-self: flex-start;
}

/* Wide screens: the preview on one side, the caption and the actions on the other. */
@container post (min-width: 44rem) {
  .preview {
    max-inline-size: none;
  }

  .cols {
    display: grid;
    grid-template-columns: minmax(0, 24rem) minmax(0, 1fr);
    gap: 24px;
    align-items: start;
  }
}

.text {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 8px;
}

.caption-text {
  margin: 0;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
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
