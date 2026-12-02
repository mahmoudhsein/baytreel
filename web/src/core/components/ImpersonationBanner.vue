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
  stopping.value = true
  errorKey.value = null
  try {
    await stopImpersonation()
    auth.setImpersonation(null)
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

.error {
  flex-basis: 100%;
  font-weight: 600;
}
</style>
