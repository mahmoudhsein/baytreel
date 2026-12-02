<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { stopImpersonation } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import AppIcon from '@/core/components/AppIcon.vue'

const { t } = useI18n()
const auth = useAuthStore()
const stopping = ref(false)
const errorKey = ref<string | null>(null)

async function stop() {
  const view = auth.impersonation
  if (!view) return
  stopping.value = true
  errorKey.value = null
  try {
    await stopImpersonation(view.id)
    auth.removeImpersonation(view.id)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    stopping.value = false
  }
}
</script>

<template>
  <div v-if="auth.impersonation" class="support-bar" role="status" data-test="impersonation-banner">
    <AppIcon name="eye" />
    <span class="spacer">
      <strong>{{ t('admin.impersonation.start') }}</strong> ·
      {{ t('admin.impersonation.banner', { agency: auth.impersonation.agencyName }) }}
    </span>
    <!-- Phones have no side menu: switch between open support views here. -->
    <select
      v-if="auth.impersonations.length > 1"
      class="input switch"
      :aria-label="t('admin.impersonation.switch')"
      :value="auth.impersonation.agencyId"
      data-test="switch-impersonation"
      @change="auth.selectAgency(($event.target as HTMLSelectElement).value)"
    >
      <option v-for="view in auth.impersonations" :key="view.id" :value="view.agencyId">
        {{ view.agencyName }}
      </option>
    </select>
    <button
      type="button"
      class="btn btn-small"
      :disabled="stopping"
      data-test="stop-impersonation"
      @click="stop"
    >
      {{ t('admin.impersonation.stop') }}
    </button>
    <span v-if="errorKey" class="error" role="alert">{{ t(errorKey) }}</span>
  </div>
</template>

<style scoped>
/* Amber, always on top, while a platform admin views an agency read-only. */
.support-bar {
  position: sticky;
  inset-block-start: 0;
  z-index: 6;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
  padding: 8px 14px;
  background: #9a6200;
  color: #fff;
  font-size: 14px;
}

.support-bar .btn {
  color: var(--ink);
}

.switch {
  flex-basis: 100%;
  min-height: 40px;
  padding-block: 6px;
}

@media (min-width: 820px) {
  /* The side menu lists the open views there. */
  .switch {
    display: none;
  }
}

.error {
  flex-basis: 100%;
  font-weight: 600;
}
</style>
