<script setup lang="ts">
import { useI18n } from 'vue-i18n'

/**
 * The BaytReel logo mark, used by the app shell (side menu and phone top bar) and the sign-in pages. `size` is in CSS pixels.
 * To swap the logo, replace `public/assets/logo-mark.png` (square, about 144 px); to change it everywhere at once, edit this file.
 */
const props = withDefaults(defineProps<{ size?: number }>(), { size: 36 })
const { t } = useI18n()
</script>

<template>
  <img src="/assets/logo-mark.png" class="brand-logo" :width="props.size" :height="props.size" :style="{ inlineSize: `${props.size}px`, blockSize: `${props.size}px` }" :alt="t('app.name')" />
</template>

<style scoped>
.brand-logo {
  display: block;
  flex: none;
  object-fit: contain;
}
</style>
