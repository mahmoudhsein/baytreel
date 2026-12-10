<script setup lang="ts">
import { nextTick, ref, useId, watch } from 'vue'
import AppIcon from './AppIcon.vue'

/**
 * A confirmation for something that can't be undone: a bottom sheet on a phone, a centred card on a wider screen.
 * Focus starts on the safe choice, Escape and a tap outside both cancel.
 */
const props = defineProps<{
  open: boolean
  title: string
  message: string
  confirmLabel: string
  cancelLabel: string
  busy?: boolean
}>()
const emit = defineEmits<{ confirm: []; cancel: [] }>()

const titleId = useId()
const messageId = useId()
const cancelButton = ref<HTMLButtonElement | null>(null)

watch(
  () => props.open,
  async (open) => {
    if (open) {
      await nextTick()
      cancelButton.value?.focus()
    }
  },
)

function cancel() {
  if (!props.busy) emit('cancel')
}
</script>

<template>
  <div v-if="open" class="backdrop" data-test="confirm-backdrop" @click.self="cancel">
    <div
      class="sheet"
      role="alertdialog"
      aria-modal="true"
      :aria-labelledby="titleId"
      :aria-describedby="messageId"
      data-test="confirm-dialog"
      @keydown.esc="cancel"
    >
      <span class="mark" aria-hidden="true"><AppIcon name="trash" /></span>
      <h2 :id="titleId">{{ title }}</h2>
      <p :id="messageId" class="muted">{{ message }}</p>
      <div class="actions">
        <button ref="cancelButton" type="button" class="btn" :disabled="busy" data-test="confirm-cancel" @click="cancel">
          {{ cancelLabel }}
        </button>
        <button type="button" class="btn danger" :disabled="busy" data-test="confirm-yes" @click="emit('confirm')">
          {{ confirmLabel }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.backdrop {
  position: fixed;
  inset: 0;
  z-index: 50;
  display: flex;
  align-items: flex-end;
  justify-content: center;
  background: rgb(15 23 30 / 0.45);
}

.sheet {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 10px;
  inline-size: 100%;
  max-inline-size: 26rem;
  padding: 24px 20px calc(20px + env(safe-area-inset-bottom));
  border-radius: 20px 20px 0 0;
  background: var(--card, #fff);
  text-align: center;
  box-shadow: 0 -8px 30px rgb(0 0 0 / 0.18);
}

@media (min-width: 600px) {
  .backdrop {
    align-items: center;
    padding: 20px;
  }

  .sheet {
    padding-block-end: 20px;
    border-radius: 20px;
  }
}

.mark {
  display: grid;
  place-items: center;
  inline-size: 48px;
  block-size: 48px;
  border-radius: 50%;
  background: var(--coral-tint);
  color: var(--coral);
}

h2 {
  margin: 0;
  font-size: 18px;
  overflow-wrap: anywhere;
}

p {
  margin: 0;
  overflow-wrap: anywhere;
}

.actions {
  display: flex;
  flex-direction: column-reverse;
  gap: 8px;
  inline-size: 100%;
  margin-block-start: 8px;
}

@media (min-width: 600px) {
  .actions {
    flex-direction: row;
    justify-content: stretch;
  }

  .actions .btn {
    flex: 1;
  }
}

.danger {
  border-color: var(--coral);
  background: var(--coral);
  color: #fff;
}

.danger:hover:not(:disabled) {
  filter: brightness(0.92);
}
</style>
