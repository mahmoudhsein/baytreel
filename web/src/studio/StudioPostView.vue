<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getPost, updatePost, POST_FORMATS, type Post, type PostFormat } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatNumber } from '@/core/format'
import { COVER_SIZES, renderCover, saveAs } from './coverImage'
import { studioFeatures } from './features'
import StudioSharePanel from './StudioSharePanel.vue'

/**
 * A social post for an approved listing (architecture §6.2): the cover in the agency's frame and a caption in
 * English and Arabic, as the user chose and edited them on the options page. Staff can download and copy, edit the saved caption, or explicitly share it to a connected page.
 */
const { t, locale } = useI18n()
const route = useRoute()
/** Opened inside the New post page, the post, languages and platforms come as props and there is no back link. */
const props = defineProps<{ postId?: string; pickedLanguages?: string[]; pickedFormats?: string[]; embedded?: boolean }>()
const id = props.postId ?? String(route.params.id)
const emit = defineEmits<{ publicationChanged: []; postChanged: [] }>()

const post = ref<Post | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const busy = ref(false)
const copied = ref(false)
/** The languages picked before generating (`?lang=en,ar`); otherwise the languages with saved text for the open format. */
const requestedLanguages = computed<('en' | 'ar')[]>(() => {
  const raw = props.pickedLanguages ?? String(route.query.lang ?? '').split(',')
  const picked = raw.filter((l): l is 'en' | 'ar' => l === 'en' || l === 'ar')
  return picked
})
const language = ref<'en' | 'ar'>(requestedLanguages.value[0] ?? (locale.value === 'ar' ? 'ar' : 'en'))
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

const languages = computed<('en' | 'ar')[]>(() => {
  if (requestedLanguages.value.length) return requestedLanguages.value
  const base = format.value === 'instagram_story' ? 'story' : format.value === 'facebook_post' ? 'facebook' : 'caption'
  const actual = (['en', 'ar'] as const).filter(l => !!form[`${base}${l === 'ar' ? 'Ar' : 'En'}` as TextKey].trim())
  return actual.length ? actual : [locale.value === 'ar' ? 'ar' : 'en']
})
watch(languages, (available) => { if (!available.includes(language.value)) language.value = available[0]! })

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
  if (!languages.value.includes(language.value)) language.value = languages.value[0]!
}

const writing = computed(() => post.value?.status === 'writing')
const coverUrl = computed(() => post.value?.photos.find((p) => p.id === cover.value)?.url ?? null)
const agencyName = computed(() => {
  const f = post.value?.frame
  return (language.value === 'ar' ? f?.agencyNameAr : f?.agencyNameEn) ?? f?.agencyNameEn ?? f?.agencyNameAr ?? ''
})
const price = computed(() => {
  const amount = post.value?.frame.priceAmount
  if (amount == null) return ''
  const value = `$${formatNumber(amount, language.value)}`
  const period = post.value?.frame.pricePeriod
  return period === 'monthly' || period === 'yearly' ? t(`listings.per.${period}`, { price: value }, { locale: language.value }) : value
})
const caption = computed(() => form[textKey.value])
const ratio = computed(() => {
  const { width, height } = COVER_SIZES[format.value]
  return `${width} / ${height}`
})
const storyText = computed(() => (language.value === 'ar' ? form.storyAr : form.storyEn))
const bandPercent = computed(() => {
  const { width, height } = COVER_SIZES[format.value]
  return Math.round(Math.min(width, height) * 0.11) / height * 100
})
const frameColor = computed(() => /^#[0-9a-f]{6}$/i.test(post.value?.frame.primaryColor ?? '') ? post.value!.frame.primaryColor! : '#0f5c6e')
const editing = ref(false)
const editText = ref('')
function startEdit() { errorKey.value = null; editText.value = caption.value; editing.value = true }
function cancelEdit() { editing.value = false; editText.value = '' }
watch([format, language], cancelEdit)
async function saveCaption() {
  if (!post.value || !editText.value.trim() || busy.value) return
  busy.value = true
  errorKey.value = null
  try {
    const values = { ...form, [textKey.value]: editText.value.trim() }
    const saved = await updatePost(id, { ...values, coverPhotoId: cover.value, formats: post.value.formats })
    fill(saved)
    cancelEdit()
    emit('postChanged')
  } catch (e) { errorKey.value = errorMessageKey(e) }
  finally { busy.value = false }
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

const downloadBlocked = ref(false)
/** Instagram takes at most ten photos in one post. */
const MAX_SHARED_PHOTOS = 10

/**
 * Draws the post's pictures as JPEGs (the cover in the agency's frame, then the other photos plain), about 1080 px wide, so each stays
 * under Facebook's 4 MB limit. Null when the browser can't read a photo into a canvas.
 */
async function renderImages(): Promise<Blob[] | null> {
  if (!coverUrl.value || !post.value) return null
  const current = post.value
  const renderingFormat = format.value
  const frame = { name: agencyName.value, price: price.value }
  const text = storyText.value
  const rtl = language.value === 'ar'
  const others = current.photos.filter((p) => p.id !== cover.value)
  const urls =
    renderingFormat === 'instagram_story'
      ? [coverUrl.value]
      : [coverUrl.value, ...others.map((p) => p.url)].slice(0, MAX_SHARED_PHOTOS)
  const blobs: Blob[] = []
  for (const [index, url] of urls.entries()) {
    const blob = await renderCover(
      url,
      frame,
      current.frame.primaryColor,
      { format: renderingFormat, text, rtl, plain: index > 0 },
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
 * Downloads the post's pictures as JPEGs (the same ones Publish sends), for staff who post by hand: they paste the copied caption
 * and attach the files in the app.
 */
async function download() {
  if (!coverUrl.value || !post.value) return
  downloadBlocked.value = false
  busy.value = true
  try {
    const blobs = await renderImages()
    if (!blobs) {
      downloadBlocked.value = true
      return
    }
    for (const [index, blob] of blobs.entries()) saveAs(blob, `baytreel-${format.value.replace('_', '-')}-${index + 1}.jpg`)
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
          :disabled="busy || editing"
          :data-test="`post-format-${f}`"
          @click="format = f"
        >{{ t(`studio.post.format.${f}`) }}</button>
      </nav>
      <nav v-if="languages.length > 1" class="tabs lang-tabs" role="tablist" data-test="post-languages">
        <button v-if="languages.includes('en')" type="button" role="tab" class="tab" :aria-selected="language === 'en'" :disabled="busy || editing" data-test="post-lang-en" @click="language = 'en'">{{ t('studio.draft.english') }}</button>
        <button v-if="languages.includes('ar')" type="button" role="tab" class="tab" :aria-selected="language === 'ar'" :disabled="busy || editing" data-test="post-lang-ar" @click="language = 'ar'">{{ t('studio.draft.arabic') }}</button>
      </nav>
      </div>
      <div class="cols">
      <div class="media">
      <div class="cover" :style="{ aspectRatio: ratio, '--band': `${bandPercent}%`, '--frame-color': frameColor }" data-test="post-cover">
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
            :disabled="writing || busy || editing"
            data-test="post-photo"
            @click="cover = p.id"
          >
            <img :src="p.url" alt="" />
          </button>
        </li>
      </ul>
      </div>
      <div class="side">
      <div v-if="editing" class="edit-caption">
        <label for="post-edit-caption">{{ t(format === 'instagram_story' ? 'studio.post.story' : 'studio.post.caption') }}</label>
        <textarea id="post-edit-caption" v-model="editText" class="input" rows="7" :dir="language === 'ar' ? 'rtl' : 'ltr'" :maxlength="format === 'instagram_story' ? 300 : 2200" :disabled="busy" data-test="post-edit-text"></textarea>
        <div class="actions">
          <button class="btn btn-primary" type="button" :disabled="busy || !editText.trim()" data-test="post-save-caption" @click="saveCaption">{{ t('studio.draft.save') }}</button>
          <button class="btn" type="button" :disabled="busy" @click="cancelEdit">{{ t('studio.share.cancel') }}</button>
        </div>
      </div>
      <div v-else-if="format !== 'instagram_story'" class="text" data-test="post-caption">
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
      <div class="actions">
        <button v-if="!embedded && !editing && !writing" type="button" class="btn" :disabled="busy" data-test="post-edit-caption" @click="startEdit">{{ t('studio.post.editCaption') }}</button>
        <button v-if="coverUrl" type="button" class="btn" :disabled="busy || writing || editing" data-test="post-download" @click="download">
          <AppIcon name="download" small />{{ t('studio.post.download') }}
        </button>
      </div>
      <p v-if="errorKey" class="error-text" role="alert" data-test="post-error">{{ t(errorKey) }}</p>
      <p v-if="downloadBlocked" class="error-text" role="alert" data-test="post-download-error">{{ t('studio.post.share_blocked') }}</p>
      <StudioSharePanel
        v-if="coverUrl && !writing"
        :key="`${format}`"
        :post-id="id"
        :platform="sharePlatform"
        :caption="editing || busy ? '' : caption"
        :render="renderImages"
        @publication-changed="emit('publicationChanged')"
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
  background: #18242b;
}

.cover img {
  display: block;
  inline-size: 100%;
  block-size: calc(100% - var(--band));
  object-fit: contain;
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
  align-items: center;
  gap: 8px;
  block-size: var(--band);
  padding-inline: 4%;
  background: var(--frame-color);
  font-size: clamp(10px, 1.1vw, 14px);
  color: #fff;
  font-weight: 600;
}

.frame span, .frame bdi { min-inline-size: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.frame bdi { flex: none; max-inline-size: 48%; }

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

.media .btn,
.side .btn {
  align-self: flex-start;
}

/* Wide screens: the preview on one side, the caption and the actions on the other. */
@container post (min-width: 34rem) {
  .preview {
    max-inline-size: none;
  }

  .cols {
    display: grid;
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
    gap: 18px;
    align-items: start;
  }
}

.actions { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.edit-caption { display: grid; gap: 8px; }
.edit-caption textarea { resize: vertical; }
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
  inset-block-end: calc(var(--band) + 12px);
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
