<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  createPost,
  getPost,
  getPosts,
  POST_FORMATS,
  removePost,
  rewritePost,
  updatePost,
  type Post,
  type PostableListing,
  type PostFormat,
} from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import StudioPostView from './StudioPostView.vue'

/**
 * Steps 2 and 3 of a post for one approved listing (architecture §6.2; step 1, the choice, is the Social page).
 * Step 2, Post settings, is one card: what to make (Instagram post, Instagram story, Facebook post; one or more),
 * the language(s) and the captions. Staff either type captions or explicitly request AI generation.
 * Preview saves the chosen texts and moves to step 3, with Share on the same page.
 * A post left without previewing is removed again.
 */
const step = defineModel<number>('step', { default: 1 })
const { t, locale } = useI18n()
const route = useRoute()
/** The post is made for an approved draft, or for one of the agency's synced listings (My listings). */
const draftId = route.params.draftId ? String(route.params.draftId) : null
const listingId = route.params.listingId ? String(route.params.listingId) : null

const draftListing = ref<PostableListing | null>(null)
/** What the header shows: the draft's listing, or for a synced listing what the new post knows about it. */
const listing = computed<{ title: string; cover: string | null } | null>(() => {
  if (draftId) return draftListing.value
  const p = post.value
  if (!p) return null
  const photo = p.photos.find((x) => x.id === p.coverPhotoId) ?? p.photos[0]
  return { title: p.frame.title ?? '', cover: photo?.url ?? null }
})
const loading = ref(true)
const errorKey = ref<string | null>(null)
const busy = ref(false)
const chosen = ref<PostFormat[]>(['instagram_post'])

const LANGUAGES = ['en', 'ar'] as const
type Language = (typeof LANGUAGES)[number]
const languages = ref<Language[]>([locale.value === 'ar' ? 'ar' : 'en'])

function toggleLanguage(l: Language) {
  languages.value = languages.value.includes(l) ? languages.value.filter((x) => x !== l) : LANGUAGES.filter((x) => x === l || languages.value.includes(x))
}

const post = ref<Post | null>(null)
const generated = ref(false)
/** Bumped on each Preview so the preview below reloads the saved post. */
const previewKey = ref(0)
const form = reactive<Record<string, string>>({})
let timer: ReturnType<typeof setTimeout> | undefined

const FORMAT_KEY: Record<PostFormat, string> = { instagram_post: 'caption', instagram_story: 'story', facebook_post: 'facebook' }
const textKey = (format: PostFormat, language: Language) => `${FORMAT_KEY[format]}${language === 'ar' ? 'Ar' : 'En'}`
const writing = computed(() => !post.value || post.value.status === 'writing')
const requestedCaptions = ref(false)
const hasCaptions = computed(() => Object.values(form).some(value => !!value.trim()))
const generationLabel = computed(() => t(hasCaptions.value ? 'studio.post.regenerateCaptions' : 'studio.post.generateCaptions'))
/** One caption box for each chosen platform and language, in the order of the chips. */
const boxes = computed(() =>
  formats.value.flatMap((format) => LANGUAGES.filter((l) => languages.value.includes(l)).map((language) => ({ format, language, key: textKey(format, language) }))),
)
const captionsReady = computed(() => boxes.value.length > 0 && boxes.value.every(b => !!form[b.key]?.trim()))
const writerMessage = computed(() => {
  const code = post.value?.writerError ?? ''
  return code === 'budget_exceeded' ? t('studio.post.budgetExceeded') : t('studio.post.writerFailed')
})

function fill(p: Post) {
  post.value = p
  for (const format of POST_FORMATS) {
    for (const language of LANGUAGES) {
      const key = textKey(format, language)
      form[key] = (p as unknown as Record<string, string | null>)[key] ?? ''
    }
  }
}

/** The captions are written in the background; check again until they are ready. */
async function poll(id: string) {
  try {
    const p = await getPost(id)
    if (p.status === 'writing') {
      post.value = p
      timer = setTimeout(() => void poll(id), 2000)
    } else if (p.writerFailed && requestedCaptions.value) {
      // Keep any text typed before the request, even if generation fails.
      post.value = p
    } else {
      fill(p)
    }
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  }
}

async function again() {
  if (!post.value || busy.value || writing.value || boxes.value.length === 0) return
  errorKey.value = null
  busy.value = true
  try {
    post.value = await rewritePost(post.value.id)
    requestedCaptions.value = true
    clearTimeout(timer)
    timer = setTimeout(() => void poll(post.value!.id), 2000)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

const formats = computed(() => POST_FORMATS.filter((f) => chosen.value.includes(f)))

function toggle(format: PostFormat) {
  chosen.value = chosen.value.includes(format)
    ? chosen.value.filter((f) => f !== format)
    : [...chosen.value, format]
}

async function generate() {
  if (busy.value || writing.value || !post.value || !captionsReady.value) return
  errorKey.value = null
  busy.value = true
  try {
    const text = (key: string) => boxes.value.some((box) => box.key === key) ? form[key]?.trim() || null : null
    await updatePost(post.value.id, {
      captionEn: text('captionEn'),
      captionAr: text('captionAr'),
      storyEn: text('storyEn'),
      storyAr: text('storyAr'),
      facebookEn: text('facebookEn'),
      facebookAr: text('facebookAr'),
      coverPhotoId: post.value.coverPhotoId,
      formats: formats.value,
    })
    generated.value = true
    previewKey.value++
    step.value = 2
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  try {
    if (draftId) draftListing.value = (await getPosts()).listings.find((l) => l.id === draftId) ?? null
    if (listingId || draftListing.value) {
      const created = await createPost({ draftId: draftId ?? undefined, listingId: listingId ?? undefined }, [...POST_FORMATS])
      post.value = created
      if (created.status === 'writing') timer = setTimeout(() => void poll(created.id), 2000)
      else fill(created)
    }
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})

onBeforeUnmount(() => {
  clearTimeout(timer)
  if (post.value && !generated.value) {
    // Leaving without Preview drops the unused post; there is nobody to tell if this fails.
    removePost(post.value.id).catch(() => undefined)
  }
})
</script>

<template>
  <section class="new">
    <p v-if="loading" class="muted">…</p>
    <p v-else-if="errorKey && !listing" class="error-text" role="alert" data-test="new-error">{{ t(errorKey) }}</p>
    <EmptyState v-else-if="!listing" icon="image" :text="t('studio.newPost.notFound')" data-test="new-not-found" />
    <template v-else>
      <div v-show="step > 0" class="card chosen" data-test="new-chosen">
        <span class="thumb">
          <img v-if="listing.cover" :src="listing.cover" alt="" />
          <AppIcon v-else name="image" />
        </span>
        <b>{{ listing.title }}</b>
      </div>
      <div v-show="step === 1" class="card settings" data-test="new-settings">
        <h2>{{ t('studio.newPost.settings') }}</h2>
        <div class="groups">
          <div class="group">
            <h3>{{ t('studio.newPost.whereFor') }}</h3>
            <div class="choices" role="group" :aria-label="t('studio.newPost.whereFor')" data-test="new-formats">
              <label
                v-for="f in POST_FORMATS"
                :key="f"
                class="choice"
                :class="{ on: chosen.includes(f) }"
                :data-test="`new-format-${f}`"
              >
                <input
                  type="checkbox"
                  class="visually-hidden"
                  :checked="chosen.includes(f)"
                  :data-test="`new-check-${f}`"
                  @change="toggle(f)"
                />
                <AppIcon name="check" small class="tick" :class="{ off: !chosen.includes(f) }" />{{ t(`studio.post.format.${f}`) }}
              </label>
            </div>
          </div>
          <div class="group">
            <h3>{{ t('studio.newPost.language') }}</h3>
            <div class="choices" role="group" :aria-label="t('studio.newPost.language')" data-test="new-languages">
              <label
                v-for="l in LANGUAGES"
                :key="l"
                class="choice"
                :class="{ on: languages.includes(l) }"
                :data-test="`new-language-${l}`"
              >
                <input
                  type="checkbox"
                  class="visually-hidden"
                  :checked="languages.includes(l)"
                  :data-test="`new-lang-check-${l}`"
                  @change="toggleLanguage(l)"
                />
                <AppIcon name="check" small class="tick" :class="{ off: !languages.includes(l) }" />{{ t(l === 'en' ? 'studio.draft.english' : 'studio.draft.arabic') }}
              </label>
            </div>
          </div>
        </div>
        <div class="captions" data-test="new-captions">
        <div class="head">
          <h2>{{ t('studio.post.caption') }}</h2>
          <button
            type="button"
            class="btn"
            :disabled="busy || writing || boxes.length === 0"
            data-test="new-again"
            @click="again"
          >
            <AppIcon name="sparkle" small />{{ generationLabel }}
          </button>
        </div>
        <p v-if="writing" class="banner banner-sea" data-test="new-writing"><AppIcon name="clock" />{{ t(requestedCaptions ? 'studio.post.writing' : 'studio.post.preparing') }}</p>
        <template v-else>
          <p v-if="post?.writerFailed" class="banner" data-test="new-writer-failed"><AppIcon name="alert" />{{ writerMessage }}</p>
          <details v-if="post?.writerDetail" class="muted small" data-test="new-writer-detail">
            <summary>{{ t('studio.draft.details') }}</summary>
            <bdi dir="ltr">{{ post.writerDetail }}</bdi>
          </details>
          <p v-if="boxes.length === 0" class="muted" data-test="new-no-caption">{{ t('studio.newPost.nothingChosen') }}</p>
          <div v-for="b in boxes" :key="b.key" class="field">
            <label :for="`caption-${b.key}`">{{ t(`studio.post.format.${b.format}`) }} · {{ t(b.language === 'en' ? 'studio.draft.english' : 'studio.draft.arabic') }}</label>
            <textarea
              :id="`caption-${b.key}`"
              v-model="form[b.key]"
              class="input caption"
              :class="{ short: b.format === 'instagram_story' }"
              :dir="b.language === 'ar' ? 'rtl' : 'ltr'"
              :disabled="busy"
              :data-test="`new-text-${b.format}-${b.language}`"
            ></textarea>
          </div>
        </template>
        </div>
      <p v-if="!writing && boxes.length && !captionsReady" class="muted small">{{ t('studio.post.captionRequired') }}</p>
      <p v-if="errorKey" class="error-text" role="alert" data-test="new-error">{{ t(errorKey) }}</p>
      <button
        type="button"
        class="btn btn-primary"
        :disabled="busy || writing || !captionsReady"
        data-test="new-generate"
        @click="generate"
      >
        <AppIcon name="sparkle" small />{{ busy ? t('studio.newPost.generating') : t('studio.newPost.generate') }}
      </button>
      </div>
      <StudioPostView
        v-if="generated && post && step === 2"
        :key="previewKey"
        :post-id="post.id"
        :picked-languages="languages"
        :picked-formats="formats"
        embedded
        data-test="new-preview"
      />
    </template>
  </section>
</template>

<style scoped>
.new {
  display: flex;
  flex-direction: column;
  gap: 16px;
  max-inline-size: 64rem;
}

.chosen {
  display: flex;
  align-items: center;
  gap: 12px;
  min-inline-size: 0;
  overflow-wrap: anywhere;
}

.thumb {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 44px;
  block-size: 44px;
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

/* The tick is always laid out, so a chip keeps its size when it is chosen or cleared. */
.tick.off {
  visibility: hidden;
}

h2 {
  margin: 0 0 2px;
  font-size: 16px;
}

p {
  margin: 0;
}

.settings {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.groups {
  display: flex;
  flex-wrap: wrap;
  gap: 16px 32px;
}

.group {
  display: flex;
  flex-direction: column;
  gap: 8px;
  min-inline-size: 0;
}

h3 {
  margin: 0;
  font-size: 14px;
  font-weight: 600;
}

.captions {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 20rem), 1fr));
  gap: 12px 16px;
  margin-block-start: 4px;
}

/* The heading, the notices and the empty message span the whole row. */
.captions > :not(.field) {
  grid-column: 1 / -1;
}

.head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.head h2 {
  margin: 0;
}

.caption {
  min-block-size: 9rem;
}

.caption.short {
  min-block-size: 6rem;
}

</style>
