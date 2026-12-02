<script setup lang="ts">
import { computed } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/core/components/AppIcon.vue'
import { useAuthStore } from '@/core/stores/auth'

const { t } = useI18n()
const auth = useAuthStore()
const agencies = computed(() => auth.me?.agencies ?? [])
</script>

<template>
  <section class="stack">
    <p class="greeting">
      {{ auth.me?.name ? t('home.helloName', { name: auth.me.name }) : t('home.hello') }}
    </p>

    <div v-if="agencies.length" class="card" data-test="agencies">
      <h2>{{ t('home.yourAgencies') }}</h2>
      <ul class="list">
        <li v-for="agency in agencies" :key="agency.id" class="row">
          <span class="agency-mark" aria-hidden="true">{{ agency.name.charAt(0) }}</span>
          <span class="spacer">{{ agency.name }}</span>
          <span class="badge">{{ t(`roles.${agency.role}`) }}</span>
        </li>
      </ul>
    </div>
    <p v-else-if="!auth.isPlatformAdmin" class="banner banner-sea" data-test="no-agency">
      <AppIcon name="clock" />{{ t('home.noAgency') }}
    </p>

    <RouterLink
      v-if="auth.isPlatformAdmin"
      :to="{ name: 'admin' }"
      class="card staff-link"
      data-test="admin-card"
    >
      <AppIcon name="shield" />
      <span class="spacer">
        <strong>{{ t('nav.admin') }}</strong>
        <span class="muted small">{{ t('home.adminHint') }}</span>
      </span>
      <AppIcon name="back" class="forward" />
    </RouterLink>
  </section>
</template>

<style scoped>
.greeting {
  margin: 0;
  font-size: 20px;
  font-weight: 600;
}

.list {
  display: grid;
  gap: 10px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.agency-mark {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 32px;
  block-size: 32px;
  border-radius: 8px;
  background: var(--sea-tint);
  color: var(--sea);
  font-weight: 700;
}

.staff-link {
  display: flex;
  align-items: center;
  gap: 12px;
  color: var(--ink);
  text-decoration: none;
}

.staff-link .spacer {
  display: flex;
  flex-direction: column;
}

/* "Go" arrow: the back arrow turned to face the reading direction. */
.forward {
  transform: scaleX(-1);
  color: var(--soft);
}

:dir(rtl) .forward {
  transform: none;
}
</style>
