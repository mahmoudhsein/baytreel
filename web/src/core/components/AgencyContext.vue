<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { stopImpersonation } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'
import AppIcon from '@/core/components/AppIcon.vue'

/**
 * Top of the side menu: the agency the app is working in. In a support view it says so (read
 * only) with End, and lists the other open support views to switch to. `compact` is the collapsed
 * menu: the agency's initial only. The default slot holds the agency's pages, shown inside the box.
 */
defineProps<{ compact?: boolean }>()
const { t, locale } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()
/** The agency's own name in the reader's language (profile), else its account name. */
const name = computed(() =>
  auth.currentAgency ? agencyStore.displayName(locale.value, auth.currentAgency.name) : '',
)
const stoppingId = ref<string | null>(null)
const errorKey = ref<string | null>(null)

async function stop(id: string) {
  stoppingId.value = id
  errorKey.value = null
  try {
    await stopImpersonation(id)
    auth.removeImpersonation(id)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    stoppingId.value = null
  }
}
</script>

<template>
  <div
    v-if="auth.currentAgency"
    class="context"
    :class="{ support: auth.impersonation, compact }"
    data-test="agency"
    :title="compact ? name : undefined"
  >
    <p v-if="auth.impersonation && !compact" class="label" data-test="support-label">
      <AppIcon name="eye" small />{{ t('admin.impersonation.start') }} ·
      {{ t('admin.impersonation.readOnly') }}
    </p>
    <div class="current">
      <span class="mark" aria-hidden="true">{{ name.charAt(0) }}</span>
      <span v-if="!compact" class="text">
        <span class="name" data-test="agency-name">{{ name }}</span>
        <small v-if="!auth.impersonation" class="muted"
          >{{ t(`roles.${auth.currentAgency.role}`) }}
          <template v-if="(auth.me?.agencies.length ?? 0) > 1">
            ·
            <RouterLink :to="{ name: 'choose-agency' }" class="switch" data-test="switch-agency">{{
              t('chooseAgency.switch')
            }}</RouterLink>
          </template>
        </small>
      </span>
      <button
        v-if="auth.impersonation && !compact"
        type="button"
        class="btn btn-ghost btn-small end"
        :disabled="stoppingId === auth.impersonation.id"
        :aria-label="t('admin.impersonation.endNamed', { agency: auth.impersonation.agencyName })"
        :data-test="`end-support-view-${auth.impersonation.agencyId}`"
        @click="stop(auth.impersonation.id)"
      >
        {{ t('admin.impersonation.end') }}
      </button>
    </div>
    <template v-if="auth.impersonation && !compact && auth.impersonations.length > 1">
      <p class="label others-label">{{ t('admin.impersonation.otherViews') }}</p>
      <ul class="others" data-test="support-views">
        <template v-for="view in auth.impersonations" :key="view.id">
          <li v-if="view.agencyId !== auth.impersonation.agencyId">
            <button
              type="button"
              class="view"
              :data-test="`support-view-${view.agencyId}`"
              @click="auth.selectAgency(view.agencyId)"
            >
              <span class="name">{{ view.agencyName }}</span>
            </button>
            <button
              type="button"
              class="btn btn-ghost btn-small end"
              :disabled="stoppingId === view.id"
              :aria-label="t('admin.impersonation.endNamed', { agency: view.agencyName })"
              :data-test="`end-support-view-${view.agencyId}`"
              @click="stop(view.id)"
            >
              {{ t('admin.impersonation.end') }}
            </button>
          </li>
        </template>
      </ul>
    </template>
    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
    <div class="pages">
      <slot />
    </div>
  </div>
</template>

<style scoped>
.switch {
  color: var(--sea);
  text-decoration: none;
  white-space: nowrap;
}

.context {
  display: grid;
  gap: 6px;
  padding: 8px 10px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--bg);
  font-size: 14px;
}

.context.support {
  border-color: color-mix(in srgb, var(--amber) 45%, var(--line));
  background: var(--amber-tint);
}

.context.compact {
  padding: 6px;
}

.context.compact .current {
  justify-content: center;
}

.pages {
  margin-inline: -4px;
  padding-block-start: 6px;
  border-block-start: 1px solid var(--line);
}

.support .pages {
  border-block-start-color: color-mix(in srgb, var(--amber) 35%, var(--line));
}

.compact .pages {
  margin-inline: 0;
}

.label {
  display: flex;
  align-items: center;
  gap: 6px;
  margin: 0;
  color: var(--soft);
  font-size: 12px;
  font-weight: 600;
}

.current {
  display: flex;
  align-items: center;
  gap: 8px;
  min-inline-size: 0;
}

.mark {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 26px;
  block-size: 26px;
  border-radius: 6px;
  background: var(--sea-tint);
  color: var(--sea);
  font-size: 12px;
  font-weight: 700;
}

.support .mark {
  background: var(--card);
  color: var(--ink);
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-inline-size: 0;
  line-height: 1.35;
}

.name {
  font-weight: 600;
  line-height: 1.3;
  overflow-wrap: anywhere;
}

.end {
  flex: none;
}

.others-label {
  margin-block-start: 4px;
}

.others {
  display: grid;
  gap: 2px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.others li {
  display: flex;
  align-items: center;
  gap: 4px;
}

.view {
  flex: 1;
  min-inline-size: 0;
  padding: 4px 0;
  border: 0;
  background: none;
  color: var(--ink);
  font: inherit;
  text-align: start;
  cursor: pointer;
}

.view .name {
  display: block;
  font-weight: 400;
}
</style>
