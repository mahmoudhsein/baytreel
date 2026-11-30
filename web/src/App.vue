<script setup lang="ts">
import { RouterLink, RouterView } from 'vue-router'
import LanguageSwitch from '@/core/components/LanguageSwitch.vue'
</script>

<template>
  <div class="layout">
    <header class="topbar">
      <RouterLink :to="{ name: 'home' }" class="brand">{{ $t('app.name') }}</RouterLink>
      <LanguageSwitch />
    </header>
    <main>
      <RouterView />
    </main>
  </div>
</template>

<style scoped>
.layout {
  max-width: 1200px;
  margin-inline: auto;
  padding: 1rem;
}

.topbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 1rem;
  margin-block-end: 1.25rem;
}

.brand {
  font-weight: 700;
  font-size: 1.2rem;
  color: var(--color-text);
  text-decoration: none;
}
</style>
