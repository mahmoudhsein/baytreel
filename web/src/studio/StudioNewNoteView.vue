<script setup lang="ts">
import { computed, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { createDraft, removePhoto, uploadPhoto } from '@/api/studio'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'

/** The fastest way to a draft: type what the agent knows, and Studio writes the listing for review. */
const { t } = useI18n()
const router = useRouter()

const note = ref('')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const noteErrorKey = ref<string | null>(null)

interface Picked {
  key: number
  name: string
  preview: string
  /** uploading, then ok (confirmed, id known) or failed. */
  state: 'uploading' | 'ok' | 'failed'
  id?: string
  errorKey?: string
}
const picked = ref<Picked[]>([])
let nextKey = 0
const uploading = computed(() => picked.value.some((p) => p.state === 'uploading'))

/** Each picture goes up as soon as it's chosen, so Create draft only has to send the note. */
async function addFiles(event: Event) {
  const input = event.target as HTMLInputElement
  const files = Array.from(input.files ?? [])
  input.value = ''
  await Promise.all(
    files.map(async (file) => {
      const item = reactive<Picked>({
        key: nextKey++,
        name: file.name,
        preview: URL.createObjectURL(file),
        state: 'uploading',
      })
      picked.value.push(item)
      try {
        item.id = (await uploadPhoto(file)).id
        item.state = 'ok'
      } catch (e) {
        item.errorKey = errorMessageKey(e)
        item.state = 'failed'
      }
    }),
  )
}

async function dropPhoto(item: Picked) {
  picked.value = picked.value.filter((p) => p.key !== item.key)
  URL.revokeObjectURL(item.preview)
  if (item.id) await removePhoto(item.id).catch(() => {})
}

async function submit() {
  errorKey.value = noteErrorKey.value = null
  busy.value = true
  try {
    const draft = await createDraft(
      note.value,
      picked.value.flatMap((p) => (p.id && p.state === 'ok' ? [p.id] : [])),
    )
    await router.push({ name: 'studio-draft', params: { id: draft.id } })
  } catch (e) {
    noteErrorKey.value = fieldErrorKeys(e).note ?? null
    if (!noteErrorKey.value) errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="note card" novalidate data-test="note-form" @submit.prevent="submit">
    <p class="muted">{{ t('studio.note.intro') }}</p>
    <div class="field">
      <label for="note">{{ t('studio.note.label') }}</label>
      <textarea
        id="note"
        v-model="note"
        class="input"
        rows="6"
        maxlength="4000"
        :placeholder="t('studio.note.placeholder')"
        :aria-invalid="noteErrorKey ? 'true' : undefined"
        data-test="note-input"
      ></textarea>
      <p v-if="noteErrorKey" class="error-text" data-test="note-error">{{ t(noteErrorKey) }}</p>
    </div>
    <div class="field">
      <label for="photos">{{ t('studio.note.photos') }}</label>
      <ul v-if="picked.length" class="thumbs" data-test="note-photos">
        <li v-for="p in picked" :key="p.key" class="thumb" :class="p.state">
          <img :src="p.preview" alt="" />
          <span v-if="p.state === 'uploading'" class="tag">{{ t('studio.note.uploading') }}</span>
          <span v-else-if="p.state === 'failed'" class="tag bad" :title="t(p.errorKey ?? 'errors.generic')">
            {{ t('studio.note.photoFailed') }}
          </span>
          <button type="button" class="x" :aria-label="t('studio.note.removePhoto')" data-test="note-photo-remove" @click="dropPhoto(p)">×</button>
        </li>
      </ul>
      <input id="photos" type="file" accept="image/jpeg,image/png,image/webp" multiple class="input" data-test="note-photo-input" @change="addFiles" />
      <p class="hint">{{ t('studio.note.photosHint') }}</p>
    </div>
    <p v-if="errorKey" class="error-text" role="alert" data-test="note-failed">{{ t(errorKey) }}</p>
    <p class="hint">{{ t('studio.note.hint') }}</p>
    <button type="submit" class="btn btn-primary btn-block" :disabled="busy || uploading" data-test="note-submit">
      <AppIcon name="sparkle" small />{{ t('studio.note.submit') }}
    </button>
  </form>
</template>

<style scoped>
.thumbs {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.thumb {
  position: relative;
  inline-size: 72px;
  block-size: 60px;
  overflow: hidden;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
}

.thumb img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.thumb.uploading img,
.thumb.failed img {
  opacity: 0.4;
}

.tag {
  position: absolute;
  inset-inline: 0;
  inset-block-end: 0;
  padding: 1px 4px;
  background: color-mix(in srgb, var(--ink) 70%, transparent);
  color: #fff;
  font-size: 11px;
  text-align: center;
}

.tag.bad {
  background: var(--coral);
}

.x {
  position: absolute;
  inset-block-start: 2px;
  inset-inline-end: 2px;
  inline-size: 20px;
  block-size: 20px;
  border: 0;
  border-radius: 50%;
  background: color-mix(in srgb, var(--ink) 70%, transparent);
  color: #fff;
  line-height: 1;
  cursor: pointer;
}

.note {
  display: flex;
  flex-direction: column;
  gap: 12px;
  max-inline-size: 40rem;
}

.note p {
  margin: 0;
}
</style>
