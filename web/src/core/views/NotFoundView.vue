<script setup lang="ts">
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import EmptyState from '@/core/components/EmptyState.vue'
import { useAuthStore } from '@/core/stores/auth'

// Inside the app the top bar already shows the title.
const auth = useAuthStore()
const { t } = useI18n()
</script>

<template>
  <section class="stack" :class="{ bare: !auth.isAuthenticated }">
    <h1 v-if="!auth.isAuthenticated">{{ t('notFound.title') }}</h1>
    <EmptyState icon="search" :text="t('notFound.body')">
      <RouterLink :to="{ name: 'home' }" class="btn btn-small">{{ t('notFound.home') }}</RouterLink>
    </EmptyState>
  </section>
</template>

<style scoped>
.bare {
  max-width: 26rem;
  margin: 15vh auto 0;
  padding: 16px;
}
</style>
