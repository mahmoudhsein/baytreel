<script setup lang="ts">
import AppIcon from './AppIcon.vue'

/** A small info icon that shows a short explanation on hover, focus or tap, for text that is not needed every time. */
defineProps<{ text: string }>()
</script>

<template>
  <span class="info" tabindex="0" role="note" :aria-label="text" :title="text" data-test="info">
    <AppIcon name="info" small />
    <span class="tip" aria-hidden="true">{{ text }}</span>
  </span>
</template>

<style scoped>
.info {
  position: relative;
  display: inline-grid;
  place-items: center;
  color: var(--soft);
  cursor: help;
  vertical-align: middle;
}

.tip {
  position: absolute;
  z-index: 10;
  inset-block-end: calc(100% + 6px);
  inset-inline-start: 50%;
  display: none;
  inline-size: max-content;
  max-inline-size: min(260px, 70vw);
  padding: 8px 10px;
  border-radius: var(--radius-sm);
  background: var(--ink, #222);
  color: #fff;
  font-size: 12px;
  font-weight: 400;
  line-height: 1.4;
  text-align: start;
  transform: translateX(-50%);
}

:dir(rtl) .tip {
  transform: translateX(50%);
}

.info:hover .tip,
.info:focus .tip {
  display: block;
}
</style>
