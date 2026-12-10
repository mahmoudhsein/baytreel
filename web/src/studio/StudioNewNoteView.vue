<script setup lang="ts">
import { ref } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { createDraft } from '@/api/studio'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'

/** The fastest way to a draft: type what the agent knows, and Studio writes the listing for review. */
const { t } = useI18n()
const router = useRouter()

const note = ref('')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const noteErrorKey = ref<string | null>(null)

async function submit() {
  errorKey.value = noteErrorKey.value = null
  busy.value = true
  try {
    const draft = await createDraft(note.value)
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
    <p v-if="errorKey" class="error-text" role="alert" data-test="note-failed">{{ t(errorKey) }}</p>
    <p class="hint">{{ t('studio.note.hint') }}</p>
    <button type="submit" class="btn btn-primary btn-block" :disabled="busy" data-test="note-submit">
      <AppIcon name="sparkle" small />{{ t('studio.note.submit') }}
    </button>
  </form>
</template>

<style scoped>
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
