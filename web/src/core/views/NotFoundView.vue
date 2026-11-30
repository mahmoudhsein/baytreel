<script setup lang="ts">
import { RouterLink } from 'vue-router'
</script>

<template>
  <section class="stack">
    <h1>{{ $t('notFound.title') }}</h1>
    <p class="muted">{{ $t('notFound.body') }}</p>
    <p>
      <RouterLink :to="{ name: 'home' }">{{ $t('notFound.home') }}</RouterLink>
    </p>
  </section>
</template>
