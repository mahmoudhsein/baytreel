<script setup lang="ts">
import { RouterLink, RouterView, useRouter } from 'vue-router'
import ImpersonationBanner from '@/core/components/ImpersonationBanner.vue'
import LanguageSwitch from '@/core/components/LanguageSwitch.vue'
import { useAuthStore } from '@/core/stores/auth'
import { signOutSession } from '@/api/auth'

const auth = useAuthStore()
const router = useRouter()

async function signOut() {
  // Signing out here works even if the server can't be reached; the session then expires on its own.
  await signOutSession().catch(() => {})
  auth.signOut()
  await router.replace({ name: 'home' })
}
</script>

<template>
  <div class="layout">
    <header class="topbar">
      <RouterLink :to="{ name: 'home' }" class="brand">{{ $t('app.name') }}</RouterLink>
      <nav class="nav">
        <RouterLink v-if="auth.isPlatformAdmin" :to="{ name: 'admin' }" data-test="admin-link">
          {{ $t('nav.admin') }}
        </RouterLink>
        <button
          v-if="auth.isAuthenticated"
          type="button"
          class="btn-link"
          data-test="sign-out"
          @click="signOut"
        >
          {{ $t('nav.signOut') }}
        </button>
        <RouterLink v-else :to="{ name: 'sign-in' }" data-test="sign-in-link">{{
          $t('nav.signIn')
        }}</RouterLink>
        <LanguageSwitch />
      </nav>
    </header>
    <ImpersonationBanner />
    <main>
      <p v-if="auth.meUnavailable" class="error-text" role="alert">
        {{ $t('errors.network_error') }}
      </p>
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

.nav {
  display: flex;
  align-items: center;
  gap: 1rem;
  flex-wrap: wrap;
}

.nav a {
  color: var(--color-accent);
  font-weight: 600;
  text-decoration: none;
}
</style>
