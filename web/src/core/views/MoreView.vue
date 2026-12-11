<script setup lang="ts">
import { RouterLink, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/core/components/AppIcon.vue'
import LanguageSwitch from '@/core/components/LanguageSwitch.vue'
import ChangePasswordCard from '@/core/components/ChangePasswordCard.vue'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'
import { signOutSession } from '@/api/auth'

const { t } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()
const router = useRouter()

async function signOut() {
  await signOutSession().catch(() => {})
  auth.signOut()
  await router.replace({ name: 'sign-in' })
}
</script>

<template>
  <section class="stack">
    <div class="card me">
      <span v-if="auth.me?.name" class="name">{{ auth.me.name }}</span>
      <span class="muted"
        ><bdi dir="ltr">{{ auth.me?.email }}</bdi></span
      >
    </div>

    <ChangePasswordCard />

    <div class="card list">
      <template v-if="auth.currentAgency && agencyStore.has('fix')">
        <RouterLink :to="{ name: 'fix-overview' }" class="item" data-test="more-fix-overview">
          <AppIcon name="chart" /><span class="spacer"
            >{{ t('nav.fix') }} · {{ t('nav.overview') }}</span
          >
        </RouterLink>
        <RouterLink :to="{ name: 'fix-exports' }" class="item" data-test="more-fix-exports">
          <AppIcon name="download" /><span class="spacer"
            >{{ t('nav.fix') }} · {{ t('nav.exports') }}</span
          >
        </RouterLink>
      </template>
      <RouterLink
        v-if="auth.currentAgency"
        :to="{ name: 'settings-profile' }"
        class="item"
        data-test="more-profile"
      >
        <AppIcon name="gear" /><span class="spacer">{{ t('nav.profile') }}</span>
      </RouterLink>
      <RouterLink v-if="auth.isPlatformAdmin" :to="{ name: 'admin' }" class="item">
        <AppIcon name="shield" /><span class="spacer">{{ t('nav.admin') }}</span>
      </RouterLink>
      <div class="item">
        <AppIcon name="globe" /><span class="spacer">{{ t('language.label') }}</span>
        <LanguageSwitch />
      </div>
      <button type="button" class="item" data-test="more-sign-out" @click="signOut">
        <AppIcon name="logout" flip /><span class="spacer">{{ t('nav.signOut') }}</span>
      </button>
    </div>
  </section>
</template>

<style scoped>
.me {
  display: flex;
  flex-direction: column;
}

.name {
  font-weight: 600;
}

.me .muted {
  overflow-wrap: anywhere;
}

.list {
  display: flex;
  flex-direction: column;
  padding-block: 4px;
}

.item {
  display: flex;
  align-items: center;
  gap: 12px;
  min-height: 48px;
  padding: 4px;
  border: 0;
  border-block-end: 1px solid var(--line2);
  background: none;
  color: var(--ink);
  font-size: 15px;
  text-align: start;
  text-decoration: none;
}

.item:last-child {
  border-block-end: 0;
}
</style>
