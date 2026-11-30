<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { listJobs, retryJob, type AdminJob } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { formatDateTime } from './format'

const { t, locale } = useI18n()
const status = ref<'dead' | 'failed'>('dead')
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
    <div class="field status">
      <label for="job-status">{{ t('admin.jobs.status') }}</label>
      <select id="job-status" v-model="status" class="input" data-test="job-status">
        <option value="dead">{{ t('admin.jobs.dead') }}</option>
        <option value="failed">{{ t('admin.jobs.failed') }}</option>
      </select>
      <p class="hint">
        {{ t(status === 'dead' ? 'admin.jobs.deadHint' : 'admin.jobs.failedHint') }}
      </p>
    </div>
    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <p v-else-if="jobs.length === 0" class="muted" data-test="no-jobs">
      {{ t('admin.jobs.empty') }}
    </p>
    <div v-else class="table-wrap card">
      <table class="table" data-test="jobs">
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
            <td dir="ltr">{{ job.type }}</td>
            <td>{{ job.attempts }} / {{ job.maxAttempts }}</td>
            <td class="error" dir="ltr">{{ job.lastError }}</td>
            <td>{{ formatDateTime(job.createdAt, locale) }}</td>
            <td>
              <button
                type="button"
                class="btn btn-small"
                :data-test="`retry-${job.id}`"
                @click="retry(job)"
              >
                {{ t('admin.jobs.retry') }}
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
  max-width: 16rem;
}

.error {
  max-width: 28rem;
  overflow-wrap: anywhere;
  font-size: 0.85rem;
}
</style>
