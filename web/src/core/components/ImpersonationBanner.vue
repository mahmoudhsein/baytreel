<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { stopImpersonation } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'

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
  <div v-if="auth.impersonation" class="banner" role="status" data-test="impersonation-banner">
    <span>{{ t('admin.impersonation.banner', { agency: auth.impersonation.agencyName }) }}</span>
    <button
      type="button"
      class="btn"
      :disabled="stopping"
      data-test="stop-impersonation"
      @click="stop"
    >
      {{ t('admin.impersonation.stop') }}
    </button>
    <span v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</span>
  </div>
</template>

<style scoped>
.banner {
  display: flex;
  align-items: center;
  gap: 1rem;
  flex-wrap: wrap;
  padding-block: 0.6rem;
  padding-inline: 1rem;
  margin-block-end: 1rem;
  border-radius: 8px;
  background: #fff4d6;
  border: 1px solid #e0b84a;
  color: #4a3500;
  font-weight: 600;
}
</style>
