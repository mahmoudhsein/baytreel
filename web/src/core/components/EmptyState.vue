<script setup lang="ts">
import AppIcon, { type IconName } from './AppIcon.vue'

/** An empty list or page (product design): an icon in a soft tile, one line, maybe an action. */
defineProps<{ icon: IconName; text: string; plain?: boolean }>()
</script>

<template>
  <div class="empty">
    <span class="ill" :class="{ plain }" aria-hidden="true"><AppIcon :name="icon" /></span>
    <p>{{ text }}</p>
    <slot />
  </div>
</template>

<style scoped>
.ill {
  display: grid;
  place-items: center;
  inline-size: 56px;
  block-size: 56px;
  border-radius: 18px;
  background: var(--sea-tint);
  color: var(--sea);
}

/* No tile: a bare muted icon that reads as decoration. */
.ill.plain {
  background: none;
  color: var(--soft);
}
</style>
