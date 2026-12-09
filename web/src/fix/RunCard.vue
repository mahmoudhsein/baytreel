<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getRun, startRun, type CheckRun } from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'

/**
 * The one Run button (architecture §4.8): checks every listing that changed since its last run and adds what it
 * finds to the same list of findings. Staff never choose a step; the full answer can take a few hours, and
 * everyone sees how the latest run is going.
 */
const emit = defineEmits<{ finished: [] }>()
const { t, te, locale } = useI18n()
const auth = useAuthStore()

const run = ref<CheckRun | null>(null)
const loaded = ref(false)
const busy = ref(false)
const errorKey = ref<string | null>(null)

const running = computed(() => run.value?.status === 'queued' || run.value?.status === 'submitted')
let timer: ReturnType<typeof setInterval> | undefined

async function load() {
  try {
    const wasRunning = running.value
    run.value = (await getRun()).latest
    loaded.value = true
    if (wasRunning && !running.value) emit('finished')
  } catch {
    // A help on top of the queue; the queue still works without it.
  }
}

onMounted(async () => {
  await load()
  // The full answer can take hours: look again every minute while a run is going.
  timer = setInterval(() => {
    if (running.value) void load()
  }, 60_000)
})
onBeforeUnmount(() => clearInterval(timer))

async function start() {
  busy.value = true
  errorKey.value = null
  try {
    run.value = await startRun()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    busy.value = false
  }
}

const reason = (error: string | null) =>
  t(
    error && te(`fix.run.reasons.${error}`)
      ? `fix.run.reasons.${error}`
      : 'fix.run.reasons.other',
  )
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <div class="card stack run" data-test="run">
    <h2><AppIcon name="sparkle" />{{ t('fix.run.title') }}</h2>
    <p class="muted small">{{ t('fix.run.body') }}</p>

    <template v-if="run">
      <p v-if="run.status === 'queued'" class="small" data-test="run-status">
        {{ t('fix.run.queued') }}
      </p>
      <p v-else-if="run.status === 'submitted'" class="small" data-test="run-status">
        {{ t('fix.run.submitted', { n: n(run.listings) }) }}
      </p>
      <p v-else-if="run.status === 'failed'" class="small error-text" data-test="run-status">
        {{ t('fix.run.failed', { reason: reason(run.error) }) }}
      </p>
      <template v-else>
        <p class="small" data-test="run-status">
          {{
            t('fix.run.done', {
              date: formatDateTime(run.completedAt, locale),
              n: n(run.listings),
              raised: n(run.raised),
            })
          }}
        </p>
        <p v-if="run.unchanged" class="muted small">
          {{ t('fix.run.unchanged', { n: n(run.unchanged) }) }}
        </p>
        <p v-if="run.failed" class="muted small">
          {{ t('fix.run.noAnswer', { n: n(run.failed) }) }}
        </p>
      </template>
    </template>
    <p v-else-if="loaded" class="muted small">{{ t('fix.run.never') }}</p>

    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
    <div v-if="auth.canReview && !running" class="row wrap start">
      <button
        type="button"
        class="btn btn-small btn-primary"
        :disabled="busy"
        data-test="run-start"
        @click="start"
      >
        {{ t('fix.run.start') }}
      </button>
    </div>
  </div>
</template>

<style scoped>
.run h2 {
  margin: 0;
}

.start {
  align-items: end;
  gap: 10px;
}

</style>
