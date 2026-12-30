<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import BackLink from '@/core/components/BackLink.vue'
import { createDraft, getDraft, rejectDraft, removePhoto, removeVoiceNote, uploadPhoto, uploadVoiceNote } from '@/api/studio'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { studioFeatures } from './features'
import StudioDraftView from './StudioDraftView.vue'

/** The fastest way to a draft: type what the agent knows, and Studio writes the listing for review. */
const { t } = useI18n()
/** `openId`: a draft opened from the list; without it this is the blank New draft composer. */
const props = defineProps<{ openId?: string }>()
const emit = defineEmits<{ changed: [] }>()

const note = ref('')
const busy = ref(false)
/** Set once Create has made the draft; its suggested listing then shows on this page. */
const draftId = ref<string | null>(null)
const photoInput = ref<HTMLInputElement | null>(null)
const noteBox = ref<HTMLTextAreaElement | null>(null)
const excerpt = computed(() => {
  const text = note.value.trim().replace(/\s+/g, ' ')
  return text.length > 80 ? `${text.slice(0, 80)}…` : text || '…'
})

/** The box grows with what is typed, up to a limit, then scrolls. */
function grow() {
  const el = noteBox.value
  if (!el) return
  el.style.blockSize = 'auto'
  el.style.blockSize = `${Math.min(el.scrollHeight, 320)}px`
}
onMounted(grow)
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
const hasPhoto = computed(() => picked.value.some((p) => p.state === 'ok' && !!p.id))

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

/** A voice note: recorded here or chosen as a file; it uploads straight away like a photo. */
const voice = ref<{ id: string; url: string } | null>(null)
const voiceBusy = ref(false)
const voiceErrorKey = ref<string | null>(null)
const recording = ref(false)
const seconds = ref(0)
const canRecord =
  typeof MediaRecorder !== 'undefined' && typeof navigator.mediaDevices?.getUserMedia === 'function'
let recorder: MediaRecorder | null = null
let stream: MediaStream | null = null
let tick: ReturnType<typeof setInterval> | undefined
const clock = computed(
  () => `${Math.floor(seconds.value / 60)}:${String(seconds.value % 60).padStart(2, '0')}`,
)

async function setVoice(audio: Blob) {
  voiceErrorKey.value = null
  voiceBusy.value = true
  try {
    if (voice.value) await removeVoiceNote(voice.value.id).catch(() => {})
    voice.value = await uploadVoiceNote(audio)
  } catch (e) {
    voice.value = null
    voiceErrorKey.value = errorMessageKey(e)
  } finally {
    voiceBusy.value = false
  }
}

async function startRecording() {
  voiceErrorKey.value = null
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: true })
  } catch {
    voiceErrorKey.value = 'errors.microphone_denied'
    return
  }
  const types = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4', 'audio/ogg']
  const mimeType = types.find((t) => MediaRecorder.isTypeSupported(t))
  const chunks: Blob[] = []
  recorder = new MediaRecorder(stream, mimeType ? { mimeType } : undefined)
  recorder.ondataavailable = (e) => chunks.push(e.data)
  recorder.onstop = () => {
    stream?.getTracks().forEach((track) => track.stop())
    void setVoice(new Blob(chunks, { type: recorder?.mimeType ?? 'audio/webm' }))
  }
  recorder.start()
  seconds.value = 0
  recording.value = true
  tick = setInterval(() => (seconds.value += 1), 1000)
}

function stopRecording() {
  clearInterval(tick)
  recording.value = false
  recorder?.stop()
}

async function dropVoice() {
  const current = voice.value
  voice.value = null
  if (current) await removeVoiceNote(current.id).catch(() => {})
}

/** Opened from the drafts list (`/studio/drafts/:id`): the same page, with that draft already made. */
onMounted(async () => {
  const existing = props.openId
  if (!existing) return
  try {
    const d = await getDraft(existing)
    note.value = d.note || d.title || ''
    picked.value = d.photos.map((p) => ({ key: nextKey++, name: '', preview: p.url, state: 'ok' as const, id: p.id }))
    voice.value = d.voiceNote
    draftId.value = d.id
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  }
})

onBeforeUnmount(() => {
  clearInterval(tick)
  stream?.getTracks().forEach((track) => track.stop())
})

async function dropPhoto(item: Picked) {
  picked.value = picked.value.filter((p) => p.key !== item.key)
  URL.revokeObjectURL(item.preview)
  if (item.id) await removePhoto(item.id).catch(() => {})
}

/** Back to the note with its text, photos and recording kept. The earlier suggestion is discarded when Create runs again. */
async function editNote() {
  discard = draftId.value
  draftId.value = null
  readyDraft.value = null
  await nextTick()
  grow()
}
let discard: string | null = null
/** Set by the draft once it is ready; the strip then offers Post. */
const readyDraft = ref<string | null>(null)
function onReady(id: string | null) {
  readyDraft.value = id
  if (id) emit('changed')
}

async function submit() {
  errorKey.value = noteErrorKey.value = null
  busy.value = true
  try {
    const draft = await createDraft(
      note.value,
      picked.value.flatMap((p) => (p.id && p.state === 'ok' ? [p.id] : [])),
      voice.value?.id,
    )
    draftId.value = draft.id
    emit('changed')
    // The suggestion made from the earlier wording is replaced, not kept as a second draft.
    if (discard) await rejectDraft(discard).catch(() => {})
    discard = null
  } catch (e) {
    noteErrorKey.value = fieldErrorKeys(e).note ?? null
    if (!noteErrorKey.value) errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="new">
    <BackLink class="back" :to="{ name: 'studio-drafts' }" :label="t('studio.drafts.title')" />
    <div v-if="draftId" class="strip card" data-test="note-strip">
      <span
        class="excerpt"
        dir="auto"
        role="link"
        tabindex="0"
        data-test="note-edit"
        @click="editNote"
        @keydown.enter="editNote"
      ><b>{{ t('studio.note.yourNote') }}</b> {{ excerpt }}</span>
      <RouterLink
        v-if="readyDraft"
        :to="{ name: 'studio-post-new', params: { draftId: readyDraft } }"
        class="btn btn-primary"
        data-test="draft-make-post"
      >
        <AppIcon name="image" small />{{ t('studio.social.make') }}
      </RouterLink>
    </div>
    <p v-else-if="errorKey && props.openId" class="error-text" role="alert" data-test="note-failed">{{ t(errorKey) }}</p>
    <form v-else class="composer card" novalidate data-test="note-form" @submit.prevent="submit">
      <label for="note" class="sr-only">{{ t('studio.note.label') }}</label>
      <textarea
        id="note"
        ref="noteBox"
        v-model="note"
        class="input"
        rows="4"
        maxlength="4000"
        :aria-invalid="noteErrorKey ? 'true' : undefined"
        data-test="note-input"
        @input="grow"
      ></textarea>
      <p v-if="noteErrorKey" class="error-text" data-test="note-error">{{ t(noteErrorKey) }}</p>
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
      <p v-if="!hasPhoto" class="warning-text small" data-test="note-photo-post-hint">{{ t('studio.note.photosForPosts') }}</p>
      <div v-if="voice" class="voice" data-test="voice-ready">
        <audio :src="voice.url" controls></audio>
        <button type="button" class="icon-btn" :aria-label="t('studio.note.removePhoto')" data-test="voice-remove" @click="dropVoice">
          <AppIcon name="close" small />
        </button>
      </div>
      <p v-if="voiceErrorKey" class="error-text" role="alert" data-test="voice-error">{{ t(voiceErrorKey) }}</p>
      <p v-if="errorKey" class="error-text" role="alert" data-test="note-failed">{{ t(errorKey) }}</p>
      <div class="bar">
        <button
          v-if="studioFeatures.voiceNotes && canRecord && !recording"
          type="button"
          class="icon-btn"
          :disabled="voiceBusy"
          :aria-label="t('studio.note.record')"
          :title="t('studio.note.record')"
          data-test="voice-record"
          @click="startRecording"
        >
          <AppIcon name="mic" />
        </button>
        <button v-if="recording" type="button" class="btn btn-danger" data-test="voice-stop" @click="stopRecording">
          {{ t('studio.note.stop') }}
        </button>
        <span v-if="recording" class="muted" data-test="voice-clock">{{ t('studio.note.recording', { time: clock }) }}</span>
        <span v-else-if="voiceBusy" class="muted">{{ t('studio.note.uploading') }}</span>
        <button
          type="button"
          class="icon-btn"
          :aria-label="t('studio.note.addPhotos')"
          :title="t('studio.note.addPhotos')"
          data-test="note-photo-add"
          @click="photoInput?.click()"
        >
          <AppIcon name="image" />
        </button>
        <input
          ref="photoInput"
          type="file"
          accept="image/jpeg,image/png,image/webp"
          multiple
          hidden
          data-test="note-photo-input"
          @change="addFiles"
        />
        <span class="grow"></span>
        <button type="submit" class="btn btn-primary" :disabled="busy || uploading || voiceBusy || recording" data-test="note-submit">
          <AppIcon name="sparkle" small />{{ t('studio.note.submit') }}
        </button>
      </div>
    </form>
    <StudioDraftView v-if="draftId" :key="draftId" :draft-id="draftId" embedded data-test="note-suggestion" @ready="onReady" />
  </div>
</template>

<style scoped>
.voice {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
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

@media (min-width: 820px) {
  .back {
    display: none;
  }
}

.new {
  display: grid;
  gap: 16px;
  align-content: start;
}

/* Before Create: one centered card, like a chat composer. */
.composer,
.strip {
  display: grid;
  gap: 12px;
  inline-size: 100%;
  max-inline-size: 640px;
  margin-inline: auto;
}

.composer textarea.input {
  min-block-size: 112px;
  max-block-size: 320px;
  resize: none;
}

.bar {
  display: flex;
  align-items: center;
  gap: 8px;
}

.grow {
  flex: 1;
}

.voice {
  display: flex;
  align-items: center;
  gap: 8px;
}

.voice audio {
  flex: 1;
  min-inline-size: 0;
  block-size: 36px;
}

/* After Create: the note shrinks to a thin strip and the listing takes the full width below. */
.strip {
  grid-template-columns: minmax(0, 1fr) auto;
  align-items: center;
  max-inline-size: none;
  padding-block: 8px;
}

.excerpt {
  min-inline-size: 0;
  padding: 0;
  border: 0;
  background: none;
  color: inherit;
  font: inherit;
  text-align: start;
  cursor: text;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.sr-only {
  position: absolute;
  inline-size: 1px;
  block-size: 1px;
  overflow: hidden;
  clip-path: inset(50%);
}

.note p {
  margin: 0;
}
</style>
