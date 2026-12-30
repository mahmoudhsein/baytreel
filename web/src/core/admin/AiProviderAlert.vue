<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiProviderAlerts, type AiProviderAlert } from '@/api/admin'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber } from '@/core/format'

const { t, locale } = useI18n()
const alerts = ref<AiProviderAlert[]>([])
let active = true
let loading = false
let timer: ReturnType<typeof setInterval> | undefined

async function refresh() {
  if (loading) return
  loading = true
  try {
    const result = await aiProviderAlerts()
    if (active && Array.isArray(result)) alerts.value = result
  } catch {
    // Keep the last known alerts if the background refresh temporarily fails.
  } finally {
    loading = false
  }
}

onMounted(() => {
  void refresh()
  timer = setInterval(() => void refresh(), 60_000)
})
onBeforeUnmount(() => {
  active = false
  clearInterval(timer)
})
</script>

<template>
  <div v-if="alerts.length" class="stack" data-test="ai-provider-alerts" role="status" aria-live="polite">
    <div v-for="alert in alerts" :key="alert.provider + ':' + alert.errorCode" class="banner" :class="{ 'banner-bad': !alert.lastSuccessfulAt }">
      <AppIcon name="alert" />
      <div class="provider-message">
        <strong>{{ t(alert.errorCode === 'provider_authentication' ? 'admin.providerAlerts.authentication.title' : 'admin.providerAlerts.billing.title', { provider: alert.provider === 'anthropic' ? 'Anthropic' : alert.provider }) }}</strong>
        <p>{{ t(alert.errorCode === 'provider_authentication' ? 'admin.providerAlerts.authentication.detail' : 'admin.providerAlerts.billing.detail', {
          count: formatNumber(alert.rejected, locale),
          time: formatDateTime(alert.lastRejectedAt, locale),
        }) }}</p>
        <p v-if="alert.lastSuccessfulAt">{{ t('admin.providerAlerts.recovered', { time: formatDateTime(alert.lastSuccessfulAt, locale) }) }}</p>
        <p v-else>{{ t(alert.errorCode === 'provider_authentication' ? 'admin.providerAlerts.authentication.action' : 'admin.providerAlerts.billing.action') }}</p>
        <a v-if="alert.provider === 'anthropic' && alert.errorCode === 'provider_authentication'" href="https://platform.claude.com/keys/api-keys" target="_blank" rel="noopener noreferrer">{{ t('admin.providerAlerts.authentication.link') }}</a>
        <a v-else-if="alert.provider === 'anthropic'" href="https://platform.claude.com/spending/billing" target="_blank" rel="noopener noreferrer">{{ t('admin.providerAlerts.billing.link') }}</a>
      </div>
    </div>
  </div>
</template>

<style scoped>
.provider-message {
  min-width: 0;
  display: grid;
  gap: 4px;
}
.provider-message p {
  margin: 0;
}
.provider-message a {
  color: inherit;
  text-decoration: underline;
  justify-self: start;
}
</style>
