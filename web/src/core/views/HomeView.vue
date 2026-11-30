<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { isApiHealthy } from '@/api/client'

const { t } = useI18n()
const healthy = ref<boolean | null>(null)

onMounted(async () => {
  healthy.value = await isApiHealthy()
})
</script>

<template>
  <section class="stack">
    <h1>{{ t('home.title') }}</h1>
    <p>{{ t('home.intro') }}</p>
    <ul class="products">
      <li>{{ t('products.fix') }}</li>
      <li>{{ t('products.studio') }}</li>
      <li>{{ t('products.assistant') }}</li>
    </ul>
    <p v-if="healthy !== null" class="status" data-test="api-status">
      {{ t('home.apiStatus') }}: {{ healthy ? t('home.apiOk') : t('home.apiDown') }}
    </p>
  </section>
</template>

<style scoped>
.products {
  padding-inline-start: 1.25rem;
}

.status {
  color: var(--color-muted);
}
</style>
