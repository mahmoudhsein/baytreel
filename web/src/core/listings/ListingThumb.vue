<script setup lang="ts">
import { ref, watch } from 'vue'
import AppIcon from '@/core/components/AppIcon.vue'

/**
 * A listing's first photo as a small thumbnail. Photos stay on the agency's own site, so a missing
 * or broken one shows a plain placeholder instead.
 */
const props = defineProps<{ src?: string | null; large?: boolean; contain?: boolean; alt?: string; fallbackLabel?: string }>()
const failed = ref(false)
watch(
  () => props.src,
  () => (failed.value = false),
)
</script>

<template>
  <span class="thumb" :class="{ large, contain }" :aria-hidden="alt ? undefined : true">
    <img
      v-if="src && !failed"
      :src="src"
      :alt="alt ?? ''"
      loading="lazy"
      referrerpolicy="no-referrer"
      @error="failed = true"
    />
    <template v-else>
      <AppIcon name="image" />
      <span v-if="fallbackLabel" class="small">{{ fallbackLabel }}</span>
    </template>
  </span>
</template>

<style scoped>
.thumb {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 64px;
  block-size: 52px;
  overflow: hidden;
  border-radius: 8px;
  background: var(--line2);
  color: var(--soft);
}

.thumb.large {
  inline-size: 100%;
  block-size: auto;
  aspect-ratio: 4 / 3;
  border-radius: var(--radius-sm);
}

.thumb img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}
.thumb.contain {
  display: flex;
  flex-direction: column;
  justify-content: center;
  align-items: center;
  gap: 4px;
}

.thumb.contain img {
  object-fit: contain;
}
</style>
