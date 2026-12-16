<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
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
 * Instagram story, Facebook post; one or more) and presses Generate. The texts are written in English and Arabic.
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const draftId = String(route.params.draftId)

const listing = ref<PostableListing | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const busy = ref(false)
const chosen = ref<PostFormat[]>(['instagram_post'])

/** The shape of each format's picture, as width over height, for the little preview. */
const shapes: Record<PostFormat, { ratio: string; label: string; icon: 'instagram' | 'facebook' }> = {
  instagram_post: { ratio: '4 / 5', label: '4:5', icon: 'instagram' },
  instagram_story: { ratio: '9 / 16', label: '9:16', icon: 'instagram' },
  facebook_post: { ratio: '1.91 / 1', label: '1.91:1', icon: 'facebook' },
}

const formats = computed(() => POST_FORMATS.filter((f) => chosen.value.includes(f)))

function toggle(format: PostFormat) {
  chosen.value = chosen.value.includes(format)
    ? chosen.value.filter((f) => f !== format)
    : [...chosen.value, format]
}

async function generate() {
  if (busy.value || formats.value.length === 0) return
  errorKey.value = null
  busy.value = true
  try {
    const post = await createPost(draftId, formats.value)
    await router.push({ name: 'studio-post', params: { id: post.id } })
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

      <div class="options" role="group" :aria-label="t('studio.newPost.choose')" data-test="new-formats">
        <label
          v-for="f in POST_FORMATS"
          :key="f"
          class="option"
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
          <span class="tick" aria-hidden="true"><AppIcon v-if="chosen.includes(f)" name="check" small /></span>
          <span class="shape-box" aria-hidden="true">
            <span class="shape" :class="{ wide: f === 'facebook_post' }" :style="{ aspectRatio: shapes[f].ratio }"><AppIcon name="image" small /></span>
          </span>
          <span class="info">
            <span class="name"><AppIcon :name="shapes[f].icon" small />{{ t(`studio.post.format.${f}`) }}</span>
            <InfoTip :text="t(`studio.social.formatHint.${f}`)" />
            <bdi class="ratio" dir="ltr">{{ shapes[f].label }}</bdi>
          </span>
        </label>
      </div>

      <p v-if="errorKey" class="error-text" role="alert" data-test="new-error">{{ t(errorKey) }}</p>
      <button
        type="button"
        class="btn btn-primary"
        :disabled="busy || formats.length === 0"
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

.options {
  display: grid;
  gap: 12px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 16rem), 1fr));
}

.option {
  position: relative;
  display: flex;
  align-items: flex-start;
  gap: 14px;
  padding: 14px;
  border: 2px solid var(--line);
  border-radius: var(--radius);
  background: var(--card, #fff);
  cursor: pointer;
  transition:
    border-color 0.15s,
    background 0.15s;
}

.option:hover {
  border-color: color-mix(in srgb, var(--sea) 45%, var(--line));
}

.option.on {
  border-color: var(--sea);
  background: var(--sea-tint);
}

.option:has(input:focus-visible) {
  outline: 2px solid color-mix(in srgb, var(--sea) 50%, transparent);
  outline-offset: 2px;
}

.tick {
  position: absolute;
  inset-block-start: 10px;
  inset-inline-end: 10px;
  display: grid;
  place-items: center;
  inline-size: 22px;
  block-size: 22px;
  border: 2px solid var(--line);
  border-radius: 50%;
  color: #fff;
}

.option.on .tick {
  border-color: var(--sea);
  background: var(--sea);
}

.shape-box {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 64px;
  block-size: 84px;
}

.shape {
  display: grid;
  place-items: center;
  max-inline-size: 100%;
  max-block-size: 100%;
  block-size: 72px;
  border-radius: 8px;
  background: linear-gradient(135deg, var(--sea-tint), color-mix(in srgb, var(--sea) 28%, var(--bg)));
  color: var(--sea);
}

.shape.wide {
  block-size: auto;
  inline-size: 64px;
}

.info {
  display: flex;
  flex: 1;
  flex-direction: column;
  align-items: flex-start;
  gap: 4px;
  min-inline-size: 0;
}

.name {
  display: flex;
  align-items: center;
  gap: 8px;
  padding-inline-end: 30px;
  font-weight: 600;
  line-height: 1.3;
}

.name :deep(svg) {
  flex: none;
}

.hint {
  line-height: 1.4;
}

.ratio {
  padding: 1px 8px;
  border-radius: 999px;
  background: color-mix(in srgb, var(--sea) 10%, transparent);
  color: var(--sea);
  font-size: 12px;
  font-weight: 600;
}
</style>
