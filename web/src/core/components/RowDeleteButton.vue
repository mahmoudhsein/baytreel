<script setup lang="ts">
import AppIcon from './AppIcon.vue'

/**
 * The delete action at the end of a list row: a quiet round icon that turns red on hover or focus. Put it inside a
 * `position: relative` row; the row's card needs room at its end (`padding-inline-end: 56px`).
 */
defineProps<{ label: string; disabled?: boolean }>()
defineEmits<{ click: [] }>()
</script>

<template>
  <button type="button" class="del" :aria-label="label" :title="label" :disabled="disabled" @click="$emit('click')">
    <AppIcon name="trash" small />
  </button>
</template>

<style scoped>
.del {
  position: absolute;
  inset-block-start: 50%;
  inset-inline-end: 8px;
  display: grid;
  place-items: center;
  inline-size: 40px;
  block-size: 40px;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: transparent;
  color: var(--soft);
  cursor: pointer;
  transform: translateY(-50%);
  transition:
    background 0.15s,
    color 0.15s;
}

.del:hover:not(:disabled),
.del:focus-visible {
  background: var(--coral-tint);
  color: var(--coral);
}

.del:focus-visible {
  outline: 2px solid color-mix(in srgb, var(--coral) 50%, transparent);
}

.del:disabled {
  opacity: 0.4;
  cursor: not-allowed;
}
</style>
