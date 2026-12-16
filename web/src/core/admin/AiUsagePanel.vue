<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiUsage, type AiUsage } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { formatNumber, formatUsd } from '@/core/format'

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
    <InfoTip :text="t('admin.aiUsage.hint')" />
    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState v-else-if="rows.length === 0" icon="chart" :text="t('admin.aiUsage.empty')" />
    <div v-else class="table-wrap card">
      <table class="table stack-on-phone" data-test="ai-usage">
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
            <td>
              <strong>{{ row.agencyName }}</strong>
            </td>
            <td class="num" :data-label="t('admin.aiUsage.calls')">
              {{ formatNumber(row.calls, locale) }}
            </td>
            <td class="num" :data-label="t('admin.aiUsage.failed')">
              {{ formatNumber(row.failed, locale) }}
            </td>
            <td class="num" :data-label="t('admin.aiUsage.refused')">
              {{ formatNumber(row.refused, locale) }}
            </td>
            <td class="num" :data-label="t('admin.aiUsage.cost')">
              <span class="ltr">{{ formatUsd(row.costUsd, locale) }}</span>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>
