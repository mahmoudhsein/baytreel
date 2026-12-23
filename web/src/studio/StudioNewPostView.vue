<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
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

/**
 * Start a post for one approved listing (architecture §6.2): the user picks what to make (Instagram post,
 * Instagram story, Facebook post; one or more) and the language(s) of the text. The captions for every platform and
 * language are written once when the page opens, and the caption boxes below follow the choices live; Generate saves
 * them and opens the preview. A post left without pressing Generate is removed again.
 */
const { t, te, locale } = useI18n()
const route = useRoute()
const router = useRouter()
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
const form = reactive<Record<string, string>>({})
let timer: ReturnType<typeof setTimeout> | undefined

const FORMAT_KEY: Record<PostFormat, string> = { instagram_post: 'caption', instagram_story: 'story', facebook_post: 'facebook' }
const textKey = (format: PostFormat, language: Language) => `${FORMAT_KEY[format]}${language === 'ar' ? 'Ar' : 'En'}`
const writing = computed(() => !post.value || post.value.status === 'writing')
/** One caption box for each chosen platform and language, in the order of the chips. */
const boxes = computed(() =>
  formats.value.flatMap((format) => LANGUAGES.filter((l) => languages.value.includes(l)).map((language) => ({ format, language, key: textKey(format, language) }))),
)
const writerMessage = computed(() => {
  const code = post.value?.writerError ?? ''
  return te(`studio.draft.${code}`) ? t(`studio.draft.${code}`) : t('studio.post.writerFailed')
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
    } else {
      fill(p)
    }
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  }
}

async function again() {
  if (!post.value || busy.value) return
  errorKey.value = null
  busy.value = true
  try {
    post.value = await rewritePost(post.value.id)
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
  if (busy.value || writing.value || !post.value || formats.value.length === 0 || languages.value.length === 0) return
  errorKey.value = null
  busy.value = true
  try {
    const text = (key: string) => form[key] || null
    await updatePost(post.value.id, {
      captionEn: text('captionEn'),
      captionAr: text('captionAr'),
      storyEn: text('storyEn'),
      storyAr: text('storyAr'),
      facebookEn: text('facebookEn'),
      facebookAr: text('facebookAr'),
      coverPhotoId: post.value.coverPhotoId,
    })
    generated.value = true
    await router.push({
      name: 'studio-post',
      params: { id: post.value.id },
      query: { lang: languages.value.join(','), formats: formats.value.join(',') },
    })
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
    // Leaving without Generate drops the unused post; there is nobody to tell if this fails.
    removePost(post.value.id).catch(() => undefined)
  }
})
</script>

<template>
  <section class="new">
    <RouterLink :to="{ name: 'studio-social' }" class="back" data-test="new-back">
      <AppIcon name="back" small flip />{{ t('studio.newPost.back') }}
    </RouterLink>
    <p v-if="loading" class="muted">…</p>
    <p v-else-if="errorKey && !listing" class="error-text" role="alert" data-test="new-error">{{ t(errorKey) }}</p>
    <EmptyState v-else-if="!listing" icon="image" :text="t('studio.newPost.notFound')" data-test="new-not-found" />
    <template v-else>
      <div class="card listing" data-test="new-listing">
        <span class="thumb">
          <img v-if="listing.cover" :src="listing.cover" alt="" />
          <AppIcon v-else name="image" />
        </span>
        <span class="text">
          <span class="muted small">{{ t('studio.newPost.for') }}</span>
          <b>{{ listing.title }}</b>
        </span>
      </div>

      <h2>{{ t('studio.newPost.choose') }}</h2>

      <div class="choices" role="group" :aria-label="t('studio.newPost.choose')" data-test="new-formats">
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
          <AppIcon v-if="chosen.includes(f)" name="check" small />{{ t(`studio.post.format.${f}`) }}
        </label>
      </div>

      <h2>{{ t('studio.newPost.language') }}</h2>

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
          <AppIcon v-if="languages.includes(l)" name="check" small />{{ t(l === 'en' ? 'studio.draft.english' : 'studio.draft.arabic') }}
        </label>
      </div>

      <div class="card captions" data-test="new-captions">
        <div class="head">
          <h2>{{ t('studio.post.caption') }}</h2>
          <button
            type="button"
            class="icon-btn"
            :disabled="busy || writing"
            :aria-label="t('studio.post.again')"
            :title="t('studio.post.again')"
            data-test="new-again"
            @click="again"
          >
            <AppIcon name="refresh" small />
          </button>
        </div>
        <p v-if="writing" class="banner banner-sea" data-test="new-writing"><AppIcon name="clock" />{{ t('studio.post.writing') }}</p>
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

      <p v-if="errorKey" class="error-text" role="alert" data-test="new-error">{{ t(errorKey) }}</p>
      <button
        type="button"
        class="btn btn-primary"
        :disabled="busy || writing || formats.length === 0 || languages.length === 0"
        data-test="new-generate"
        @click="generate"
      >
        <AppIcon name="sparkle" small />{{ busy ? t('studio.newPost.generating') : t('studio.newPost.generate') }}
      </button>
    </template>
  </section>
</template>

<style scoped>
.new {
  display: flex;
  flex-direction: column;
  gap: 16px;
  max-inline-size: 46rem;
}

h2 {
  margin: 0 0 2px;
  font-size: 16px;
}

p {
  margin: 0;
}

.back {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  align-self: flex-start;
  color: var(--sea);
  text-decoration: none;
}

.listing {
  display: flex;
  align-items: center;
  gap: 12px;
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

.captions {
  display: flex;
  flex-direction: column;
  gap: 12px;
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

.text {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
  overflow-wrap: anywhere;
}
</style>
