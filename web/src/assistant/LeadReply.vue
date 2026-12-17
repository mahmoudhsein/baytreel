<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { markDraftCopied, type LeadSearch } from '@/api/assistant'

/**
 * The reply BaytReel drafted around the listings it found. Staff edit it here, copy it and send it
 * themselves; nothing is sent from this box (docs/assistant-plan.md, step 3).
 */
const props = defineProps<{ leadId: string; search: LeadSearch; busy: boolean }>()
defineEmits<{ retry: [] }>()
const { t } = useI18n()

/** The drafted reply, which staff edit here before copying it; a new draft replaces their edits. */
const reply = ref(props.search.draft.text ?? '')
const copied = ref(false)
watch(
  () => props.search.draft.text,
  (text) => {
    reply.value = text ?? ''
    copied.value = false
  },
)

async function copyReply() {
  try {
    await navigator.clipboard.writeText(reply.value)
  } catch {
    // Clipboard can be blocked; the text stays in the box to copy by hand.
    return
  }
  copied.value = true
  setTimeout(() => (copied.value = false), 2000)
  void markDraftCopied(props.leadId).catch(() => {})
}

const draftErrorKey = computed(() =>
  props.search.draft.error === 'budget_exceeded'
    ? 'assistant.search.budget'
    : 'assistant.search.draftFailed',
)
</script>

<template>
  <div v-if="search.state === 'done'" class="reply" data-test="search-reply">
    <label for="reply-text">{{ t('assistant.search.reply') }}</label>
    <template v-if="search.draft.text !== null">
      <textarea
        id="reply-text"
        v-model="reply"
        class="input"
        rows="5"
        dir="auto"
        data-test="reply-text"
      />
      <div class="actions">
        <button
          type="button"
          class="btn btn-primary"
          :disabled="!reply.trim()"
          data-test="reply-copy"
          @click="copyReply"
        >
          {{ copied ? t('assistant.search.copied') : t('assistant.search.copy') }}
        </button>
        <button
          type="button"
          class="btn"
          :disabled="busy"
          data-test="reply-again"
          @click="$emit('retry')"
        >
          {{ t('assistant.search.again') }}
        </button>
        <InfoTip :text="t('assistant.search.replyHint')" />
      </div>
    </template>
    <template v-else>
      <p class="error-text" data-test="reply-failed">{{ t(draftErrorKey) }}</p>
      <button
        type="button"
        class="btn"
        :disabled="busy"
        data-test="reply-again"
        @click="$emit('retry')"
      >
        {{ t('assistant.search.again') }}
      </button>
    </template>
  </div>
</template>

<style scoped>
.reply {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.reply label {
  font-weight: 600;
}

.actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
</style>
