<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { listJobs, retryJob, type AdminJob } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { formatDateTime } from '@/core/format'
import AppIcon from '@/core/components/AppIcon.vue'

const { t, locale } = useI18n()
const statuses = ['dead', 'failed'] as const
const status = ref<(typeof statuses)[number]>('dead')
const jobs = ref<AdminJob[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    jobs.value = await listJobs(status.value)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(load)
watch(status, load)

async function retry(job: AdminJob) {
  errorKey.value = null
  try {
    await retryJob(job.id)
    jobs.value = jobs.value.filter((j) => j.id !== job.id)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  }
}
</script>

<template>
  <div class="stack">
    <div class="stack status">
      <div class="chips" role="group" :aria-label="t('admin.jobs.status')">
        <button
          v-for="option in statuses"
          :key="option"
          type="button"
          class="chip"
          :aria-pressed="status === option"
          :data-test="`job-status-${option}`"
          @click="status = option"
        >
          {{ t(`admin.jobs.${option}`) }}
        </button>
      </div>
      <InfoTip :text="t(status === 'dead' ? 'admin.jobs.deadHint' : 'admin.jobs.failedHint')" />
    </div>
    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState
      v-else-if="jobs.length === 0"
      icon="check"
      :text="t('admin.jobs.empty')"
      data-test="no-jobs"
    />
    <div v-else class="table-wrap card">
      <table class="table stack-on-phone" data-test="jobs">
        <thead>
          <tr>
            <th>{{ t('admin.jobs.type') }}</th>
            <th>{{ t('admin.jobs.attempts') }}</th>
            <th>{{ t('admin.jobs.lastError') }}</th>
            <th>{{ t('admin.jobs.created') }}</th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="job in jobs" :key="job.id">
            <td>
              <span class="ltr">{{ job.type }}</span>
            </td>
            <td class="num" :data-label="t('admin.jobs.attempts')">
              {{ job.attempts }} / {{ job.maxAttempts }}
            </td>
            <td class="error" :data-label="t('admin.jobs.lastError')">
              <span class="ltr">{{ job.lastError }}</span>
            </td>
            <td :data-label="t('admin.jobs.created')">
              {{ formatDateTime(job.createdAt, locale) }}
            </td>
            <td>
              <button
                type="button"
                class="btn"
                :data-test="`retry-${job.id}`"
                @click="retry(job)"
              >
                <AppIcon name="refresh" small />{{ t('admin.jobs.retry') }}
              </button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<style scoped>
.status {
  gap: 6px;
}

.error {
  max-width: 28rem;
  overflow-wrap: anywhere;
  font-size: 0.85rem;
}
</style>
