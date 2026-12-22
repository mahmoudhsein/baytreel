<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  createPost,
  getPosts,
  POST_FORMATS,
  type PostableListing,
  type PostFormat,
} from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import EmptyState from '@/core/components/EmptyState.vue'

/**
 * Start a post for one approved listing (architecture §6.2): the user picks what to make (Instagram post,
 * Instagram story, Facebook post; one or more) and the language(s) of the text, then presses Generate.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const draftId = String(route.params.draftId)

const listing = ref<PostableListing | null>(null)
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

const formats = computed(() => POST_FORMATS.filter((f) => chosen.value.includes(f)))

function toggle(format: PostFormat) {
  chosen.value = chosen.value.includes(format)
    ? chosen.value.filter((f) => f !== format)
    : [...chosen.value, format]
}

async function generate() {
  if (busy.value || formats.value.length === 0 || languages.value.length === 0) return
  errorKey.value = null
  busy.value = true
  try {
    const post = await createPost(draftId, formats.value)
    await router.push({ name: 'studio-post', params: { id: post.id }, query: { lang: languages.value.join(',') } })
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  try {
    listing.value = (await getPosts()).listings.find((l) => l.id === draftId) ?? null
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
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
            :disabled="busy"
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
            :disabled="busy"
            :data-test="`new-lang-check-${l}`"
            @change="toggleLanguage(l)"
          />
          <AppIcon v-if="languages.includes(l)" name="check" small />{{ t(l === 'en' ? 'studio.draft.english' : 'studio.draft.arabic') }}
        </label>
      </div>

      <p v-if="errorKey" class="error-text" role="alert" data-test="new-error">{{ t(errorKey) }}</p>
      <button
        type="button"
        class="btn btn-primary"
        :disabled="busy || formats.length === 0 || languages.length === 0"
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

.text {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
  overflow-wrap: anywhere;
}
</style>
