<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiUsage, type AiUsage } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { formatNumber, formatUsd } from './format'

const { t, locale } = useI18n()
const rows = ref<AiUsage[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)

onMounted(async () => {
  try {
    rows.value = await aiUsage()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <div class="stack">
    <p class="hint">{{ t('admin.aiUsage.hint') }}</p>
    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <p v-else-if="rows.length === 0" class="muted">{{ t('admin.aiUsage.empty') }}</p>
    <div v-else class="table-wrap card">
      <table class="table" data-test="ai-usage">
        <thead>
          <tr>
            <th>{{ t('admin.aiUsage.agency') }}</th>
            <th>{{ t('admin.aiUsage.calls') }}</th>
            <th>{{ t('admin.aiUsage.failed') }}</th>
            <th>{{ t('admin.aiUsage.refused') }}</th>
            <th>{{ t('admin.aiUsage.cost') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in rows" :key="row.agencyId">
            <td>{{ row.agencyName }}</td>
            <td>{{ formatNumber(row.calls, locale) }}</td>
            <td>{{ formatNumber(row.failed, locale) }}</td>
            <td>{{ formatNumber(row.refused, locale) }}</td>
            <td>{{ formatUsd(row.costUsd, locale) }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>
