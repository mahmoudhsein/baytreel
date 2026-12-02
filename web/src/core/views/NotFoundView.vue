<script setup lang="ts">
import { RouterLink } from 'vue-router'
import { useAuthStore } from '@/core/stores/auth'

// Inside the app the top bar already shows the title.
const auth = useAuthStore()
</script>

<template>
  <section class="stack" :class="{ bare: !auth.isAuthenticated }">
    <h1 v-if="!auth.isAuthenticated">{{ $t('notFound.title') }}</h1>
    <p class="muted">{{ $t('notFound.body') }}</p>
    <p>
      <RouterLink :to="{ name: 'home' }">{{ $t('notFound.home') }}</RouterLink>
    </p>
  </section>
</template>

<style scoped>
.bare {
  max-width: 26rem;
  margin: 15vh auto 0;
  padding: 16px;
}
</style>
