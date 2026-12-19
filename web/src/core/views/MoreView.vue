<script setup lang="ts">
import { RouterLink, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/core/components/AppIcon.vue'
import LanguageSwitch from '@/core/components/LanguageSwitch.vue'
import ChangePasswordCard from '@/core/components/ChangePasswordCard.vue'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'
import { signOutSession } from '@/api/auth'
import type { IconName } from '@/core/components/AppIcon.vue'

const { t } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()
const router = useRouter()

/** Admin sections BaytReel staff reach from here on a phone. */
const adminItems: { name: string; icon: IconName; labelKey: string }[] = [
  { name: 'admin-agencies', icon: 'users', labelKey: 'admin.tabs.agencies' },
  { name: 'admin-sources', icon: 'link', labelKey: 'admin.tabs.sources' },
  { name: 'admin-jobs', icon: 'refresh', labelKey: 'admin.tabs.jobs' },
  { name: 'admin-ai-usage', icon: 'chart', labelKey: 'admin.tabs.aiUsage' },
]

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
      <template v-if="auth.isPlatformAdmin">
        <RouterLink
          v-for="item in adminItems"
          :key="item.name"
          :to="{ name: item.name }"
          class="item"
          :data-test="`more-${item.name}`"
        >
          <AppIcon :name="item.icon" /><span class="spacer">{{ t(item.labelKey) }}</span>
        </RouterLink>
      </template>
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
