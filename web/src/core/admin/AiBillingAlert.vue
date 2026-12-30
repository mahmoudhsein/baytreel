<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiBillingAlerts, type AiBillingAlert } from '@/api/admin'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber } from '@/core/format'

const { t, locale } = useI18n()
const alerts = ref<AiBillingAlert[]>([])
let active = true
let loading = false
let timer: ReturnType<typeof setInterval> | undefined

async function refresh() {
  if (loading) return
  loading = true
  try {
    const result = await aiBillingAlerts()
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
  <div v-if="alerts.length" class="stack" data-test="ai-billing-alerts" role="status" aria-live="polite">
    <div v-for="alert in alerts" :key="alert.provider" class="banner" :class="{ 'banner-bad': !alert.lastSuccessfulAt }">
      <AppIcon name="alert" />
      <div class="billing-message">
        <strong>{{ t('admin.billingAlerts.title', { provider: alert.provider === 'anthropic' ? 'Anthropic' : alert.provider }) }}</strong>
        <p>{{ t('admin.billingAlerts.detail', {
          count: formatNumber(alert.rejected, locale),
          time: formatDateTime(alert.lastRejectedAt, locale),
        }) }}</p>
        <p v-if="alert.lastSuccessfulAt">{{ t('admin.billingAlerts.recovered', { time: formatDateTime(alert.lastSuccessfulAt, locale) }) }}</p>
        <p v-else>{{ t('admin.billingAlerts.action') }}</p>
        <a v-if="alert.provider === 'anthropic'" href="https://platform.claude.com/spending/billing" target="_blank" rel="noopener noreferrer">{{ t('admin.billingAlerts.checkBilling') }}</a>
      </div>
    </div>
  </div>
</template>

<style scoped>
.billing-message {
  min-width: 0;
  display: grid;
  gap: 4px;
}
.billing-message p {
  margin: 0;
}
.billing-message a {
  color: inherit;
  text-decoration: underline;
  justify-self: start;
}
</style>
