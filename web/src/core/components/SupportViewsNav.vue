<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { stopImpersonation } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import AppIcon from '@/core/components/AppIcon.vue'

/** Side menu: every open support view, to switch between agencies or end one. */
const { t } = useI18n()
const auth = useAuthStore()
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
  <template v-if="auth.impersonations.length">
    <p class="nav-heading">{{ t('admin.impersonation.views') }}</p>
    <ul class="views" data-test="support-views">
      <li
        v-for="view in auth.impersonations"
        :key="view.id"
        :class="{ on: view.agencyId === auth.impersonation?.agencyId }"
      >
        <button
          type="button"
          class="view"
          :aria-current="view.agencyId === auth.impersonation?.agencyId ? 'true' : undefined"
          :data-test="`support-view-${view.agencyId}`"
          @click="auth.selectAgency(view.agencyId)"
        >
          <AppIcon name="eye" small />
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
    </ul>
    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
  </template>
</template>

<style scoped>
.nav-heading {
  margin: 12px 10px 0;
  color: var(--soft);
  font-size: 12px;
  font-weight: 600;
}

.views {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.views li {
  display: flex;
  align-items: center;
  gap: 4px;
  border-radius: var(--radius-sm);
}

.views li.on {
  background: var(--amber-tint);
}

.view {
  display: flex;
  flex: 1;
  align-items: center;
  gap: 8px;
  min-inline-size: 0;
  padding: 8px 10px;
  border: 0;
  background: none;
  color: var(--ink);
  font: inherit;
  font-size: 15px;
  text-align: start;
  cursor: pointer;
}

.views li.on .view {
  font-weight: 600;
}

.name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.end {
  flex: none;
}
</style>
