<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, onBeforeUnmount, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { createDraft, removePhoto, removeVoiceNote, uploadPhoto, uploadVoiceNote } from '@/api/studio'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { studioFeatures } from './features'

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

async function chooseAudio(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (file) await setVoice(file)
}

async function dropVoice() {
  const current = voice.value
  voice.value = null
  if (current) await removeVoiceNote(current.id).catch(() => {})
}

onBeforeUnmount(() => {
  clearInterval(tick)
  stream?.getTracks().forEach((track) => track.stop())
})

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
      voice.value?.id,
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
    <div class="field main">
      <label for="note">{{ t('studio.note.label') }}</label>
      <textarea
        id="note"
        v-model="note"
        class="input"
        rows="6"
        maxlength="4000"
       
        :aria-invalid="noteErrorKey ? 'true' : undefined"
        data-test="note-input"
      ></textarea>
      <p v-if="noteErrorKey" class="error-text" data-test="note-error">{{ t(noteErrorKey) }}</p>
    </div>
    <div v-if="studioFeatures.voiceNotes" class="field side" data-test="note-voice">
      <label class="with-tip">{{ t('studio.note.voice') }}<InfoTip :text="t('studio.note.voiceHint')" /></label>
      <div class="voice">
        <button
          v-if="canRecord && !recording"
          type="button"
          class="btn"
          :disabled="voiceBusy"
          data-test="voice-record"
          @click="startRecording"
        >
          <AppIcon name="plus" small />{{ t('studio.note.record') }}
        </button>
        <button v-if="recording" type="button" class="btn btn-danger" data-test="voice-stop" @click="stopRecording">
          {{ t('studio.note.stop') }}
        </button>
        <span v-if="recording" class="muted" data-test="voice-clock">{{ t('studio.note.recording', { time: clock }) }}</span>
        <span v-else-if="voiceBusy" class="muted">{{ t('studio.note.uploading') }}</span>
      </div>
      <div v-if="voice" class="voice" data-test="voice-ready">
        <audio :src="voice.url" controls></audio>
        <span class="notice">{{ t('studio.note.voiceReady') }}</span>
        <button type="button" class="btn btn-danger" data-test="voice-remove" @click="dropVoice">{{ t('studio.note.removePhoto') }}</button>
      </div>
      <label v-if="studioFeatures.audioUpload" class="choose">
        <InfoTip :text="t('studio.note.chooseAudio')" />
        <input type="file" accept="audio/*" class="input" data-test="voice-input" @change="chooseAudio" />
      </label>
      <p v-if="voiceErrorKey" class="error-text" role="alert" data-test="voice-error">{{ t(voiceErrorKey) }}</p>
    </div>
    <div class="field side">
      <label for="photos" class="with-tip">{{ t('studio.note.photos') }}<InfoTip :text="t('studio.note.photosHint')" /></label>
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
    </div>
    <p v-if="errorKey" class="error-text" role="alert" data-test="note-failed">{{ t(errorKey) }}</p>
    <div class="actions">
      <button type="submit" class="btn btn-primary" :disabled="busy || uploading || voiceBusy || recording" data-test="note-submit">
        <AppIcon name="sparkle" small />{{ t('studio.note.submit') }}
      </button>
    </div>
  </form>
</template>

<style scoped>
.voice {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
}

.choose {
  display: grid;
  gap: 4px;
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

.note {
  display: grid;
  gap: 16px;
  grid-template-columns: 1fr;
}

.note .error-text,
.note .actions {
  grid-column: 1 / -1;
}

/* Desktop: the note takes the left column; voice note and photos stack on the right. */
@media (min-width: 900px) {
  .note {
    grid-template-columns: minmax(0, 3fr) minmax(0, 2fr);
    align-items: start;
    column-gap: 24px;
    padding: 24px;
  }

  .note .main {
    grid-column: 1;
    grid-row: 1 / span 2;
  }

  .note .side {
    grid-column: 2;
  }

  .note textarea.input {
    min-height: 320px;
  }
}

.note p {
  margin: 0;
}
</style>
