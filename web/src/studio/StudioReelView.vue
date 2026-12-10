<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRoute, RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getReel, type ReelFrame } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatNumber } from '@/core/format'
import { ReelPhotosError, ReelUnsupportedError, canMakeReel, renderReel } from './reel'
import { saveAs } from './coverImage'

/**
 * The reel for a post (architecture §6.2): the plan comes from the listing's photos and facts; staff change the
 * words, order and timing, and the video is made in the browser. Nothing is published.
 */
const { t, locale } = useI18n()
const route = useRoute()
const id = String(route.params.id)

interface Row extends ReelFrame {
  key: number
}
const frames = ref<Row[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)
const language = ref<'en' | 'ar'>('en')
const busy = ref(false)
const progress = ref(0)
const video = ref<{ url: string; blob: Blob } | null>(null)
const supported = canMakeReel()

const total = computed(() => frames.value.reduce((sum, f) => sum + f.seconds, 0))
const percent = computed(() => formatNumber(Math.round(progress.value * 100), locale.value))

function move(index: number, by: number) {
  const target = index + by
  if (target < 0 || target >= frames.value.length) return
  const next = [...frames.value]
  const [row] = next.splice(index, 1)
  next.splice(target, 0, row!)
  frames.value = next
  video.value = null
}

function remove(index: number) {
  if (frames.value.length <= 1) return
  frames.value = frames.value.filter((_, i) => i !== index)
  video.value = null
}

function clearVideo() {
  if (video.value) URL.revokeObjectURL(video.value.url)
  video.value = null
}

async function make() {
  errorKey.value = null
  clearVideo()
  busy.value = true
  progress.value = 0
  try {
    const blob = await renderReel(
      frames.value.map((f) => ({
        url: f.url,
        text: language.value === 'ar' ? f.textAr : f.textEn,
        seconds: f.seconds,
      })),
      { rtl: language.value === 'ar', onProgress: (done) => (progress.value = done) },
    )
    video.value = { blob, url: URL.createObjectURL(blob) }
  } catch (e) {
    errorKey.value =
      e instanceof ReelUnsupportedError
        ? 'studio.reel.unsupported'
        : e instanceof ReelPhotosError
          ? 'studio.reel.photosBlocked'
          : errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  try {
    const reel = await getReel(id)
    frames.value = reel.frames.map((f, key) => ({ ...f, key }))
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
onBeforeUnmount(clearVideo)
</script>

<template>
  <section class="reel">
    <RouterLink :to="{ name: 'studio-post', params: { id } }" class="back" data-test="reel-back">
      <AppIcon name="back" small flip />{{ t('studio.reel.back') }}
    </RouterLink>
    <p v-if="loading" class="muted">…</p>
    <template v-else>
      <p v-if="!frames.length && !errorKey" class="banner" data-test="reel-empty">
        <AppIcon name="alert" />{{ t('studio.reel.noPhotos') }}
      </p>
      <div v-if="frames.length" class="split">
        <div class="card stack">
          <p class="muted small">{{ t('studio.reel.intro') }}</p>
          <nav class="tabs" role="tablist">
            <button type="button" role="tab" class="tab" :aria-selected="language === 'en'" data-test="reel-lang-en" @click="language = 'en'; clearVideo()">{{ t('studio.draft.english') }}</button>
            <button type="button" role="tab" class="tab" :aria-selected="language === 'ar'" data-test="reel-lang-ar" @click="language = 'ar'; clearVideo()">{{ t('studio.draft.arabic') }}</button>
          </nav>
          <ol class="frames" data-test="reel-frames">
            <li v-for="(f, i) in frames" :key="f.key" class="frame card">
              <img :src="f.url" alt="" />
              <div class="fields">
                <input
                  v-if="language === 'en'"
                  v-model="f.textEn"
                  class="input"
                  dir="ltr"
                  :aria-label="t('studio.reel.text')"
                  :disabled="busy"
                  data-test="reel-text"
                  @input="clearVideo"
                />
                <input
                  v-else
                  v-model="f.textAr"
                  class="input"
                  dir="rtl"
                  :aria-label="t('studio.reel.text')"
                  :disabled="busy"
                  data-test="reel-text"
                  @input="clearVideo"
                />
                <div class="row">
                  <label class="small muted">
                    {{ t('studio.reel.seconds') }}
                    <select v-model.number="f.seconds" class="input slim" :disabled="busy" data-test="reel-seconds" @change="clearVideo">
                      <option v-for="s in [2, 3, 4, 5, 6, 8]" :key="s" :value="s">{{ formatNumber(s, locale) }}</option>
                    </select>
                  </label>
                  <span class="grow"></span>
                  <button type="button" class="btn btn-small" :disabled="busy || i === 0" :aria-label="t('studio.reel.up')" data-test="reel-up" @click="move(i, -1)">↑</button>
                  <button type="button" class="btn btn-small" :disabled="busy || i === frames.length - 1" :aria-label="t('studio.reel.down')" data-test="reel-down" @click="move(i, 1)">↓</button>
                  <button type="button" class="btn btn-small" :disabled="busy || frames.length <= 1" :aria-label="t('studio.reel.remove')" data-test="reel-remove" @click="remove(i)">×</button>
                </div>
              </div>
            </li>
          </ol>
          <p class="muted small">{{ t('studio.reel.length', { seconds: formatNumber(total, locale) }) }}</p>
        </div>

        <div class="card stack">
          <p v-if="!supported" class="banner" data-test="reel-unsupported">
            <AppIcon name="alert" />{{ t('studio.reel.unsupported') }}
          </p>
          <p v-if="errorKey" class="error-text" role="alert" data-test="reel-error">{{ t(errorKey) }}</p>
          <button type="button" class="btn btn-primary" :disabled="busy || !supported" data-test="reel-make" @click="make">
            <AppIcon name="image" small />{{ busy ? t('studio.reel.making', { percent }) : t('studio.reel.make') }}
          </button>
          <template v-if="video">
            <video :src="video.url" class="player" controls playsinline data-test="reel-video"></video>
            <button type="button" class="btn" data-test="reel-download" @click="saveAs(video.blob, 'baytreel-reel.mp4')">
              <AppIcon name="download" small />{{ t('studio.reel.download') }}
            </button>
          </template>
          <p class="muted small">{{ t('studio.reel.hint') }}</p>
        </div>
      </div>
    </template>
  </section>
</template>

<style scoped>
.reel {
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

.frames {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.frame {
  display: flex;
  gap: 12px;
}

.frame img {
  flex: none;
  inline-size: 72px;
  block-size: 128px;
  border-radius: 8px;
  object-fit: cover;
}

.fields {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 8px;
  min-inline-size: 0;
}

.row {
  display: flex;
  align-items: center;
  gap: 6px;
}

.slim {
  inline-size: auto;
}

.player {
  inline-size: 100%;
  max-block-size: 70vh;
  border-radius: 12px;
  background: #000;
}
</style>
