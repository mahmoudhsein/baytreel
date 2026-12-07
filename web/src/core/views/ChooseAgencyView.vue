<script setup lang="ts">
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/core/components/AppIcon.vue'
import LanguageSwitch from '@/core/components/LanguageSwitch.vue'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Choose an agency (product design, "Choose agency"): shown after sign-in to people who belong to
 * more than one agency, and reachable later from the agency switcher. Each row shows the role there.
 */
const { t } = useI18n()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()

async function choose(id: string) {
  auth.selectAgency(id)
  const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
  const isInternal = redirect.startsWith('/') && !redirect.startsWith('//')
  await router.replace(isInternal ? redirect : '/')
}
</script>

<template>
  <div class="auth">
    <section class="box">
      <p class="brand"><span class="brand-mark" aria-hidden="true">B</span>{{ t('app.name') }}</p>
      <div class="heading">
        <h1>{{ t('chooseAgency.title') }}</h1>
        <p class="muted">{{ t('chooseAgency.subtitle') }}</p>
      </div>

      <ul class="card agencies" data-test="agencies">
        <li v-for="agency in auth.me?.agencies ?? []" :key="agency.id">
          <button
            type="button"
            class="agency"
            :aria-current="
              !auth.impersonation && auth.currentAgency?.id === agency.id ? 'true' : undefined
            "
            :data-test="`agency-${agency.slug}`"
            @click="choose(agency.id)"
          >
            <span class="mark" aria-hidden="true">{{ agency.name.charAt(0) }}</span>
            <span class="text">
              <strong>{{ agency.name }}</strong>
              <span class="muted small">{{ t(`roles.${agency.role}`) }}</span>
            </span>
            <AppIcon name="arrow" small flip />
          </button>
        </li>
      </ul>

      <RouterLink
        v-if="auth.isPlatformAdmin"
        :to="{ name: 'admin' }"
        class="btn btn-ghost"
        data-test="admin"
      >
        <AppIcon name="shield" small />{{ t('chooseAgency.admin') }}
      </RouterLink>
      <LanguageSwitch class="language" />
    </section>
  </div>
</template>

<style scoped>
.auth {
  display: grid;
  place-items: center;
  min-height: 100vh;
  padding: 24px 16px;
  background: linear-gradient(180deg, var(--sea-tint), var(--bg) 60%);
}

.box {
  display: flex;
  flex-direction: column;
  gap: 16px;
  width: 100%;
  max-width: 400px;
}

.brand {
  margin: 0;
  font-size: 20px;
}

.brand-mark {
  inline-size: 32px;
  block-size: 32px;
  border-radius: 9px;
}

.heading {
  display: grid;
  gap: 4px;
}

.heading h1 {
  font-size: 26px;
  letter-spacing: -0.02em;
  line-height: 1.15;
}

.heading p {
  margin: 0;
}

.agencies {
  margin: 0;
  padding: 4px 12px;
  list-style: none;
}

.agencies li + li {
  border-block-start: 1px solid var(--line2);
}

.agency {
  display: flex;
  align-items: center;
  gap: 12px;
  inline-size: 100%;
  padding: 12px 0;
  border: 0;
  background: none;
  color: var(--ink);
  text-align: start;
}

.agency[aria-current='true'] .mark {
  background: var(--sea);
  color: var(--on-sea);
}

.mark {
  display: grid;
  flex: none;
  place-items: center;
  inline-size: 38px;
  block-size: 38px;
  border-radius: 8px;
  background: var(--sea-tint);
  color: var(--sea);
  font-weight: 700;
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-inline-size: 0;
}

.language {
  align-self: center;
}
</style>
