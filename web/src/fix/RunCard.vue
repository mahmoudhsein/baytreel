<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getRun, type CheckRun } from '@/api/fix'
import { formatDateTime, formatNumber } from '@/core/format'

/**
 * How the latest check is going, shown small on the Listings page (architecture §4.8). Nobody starts it: the rule
 * checks and the review of changed listings run by themselves after every sync. The full answer can take a few
 * hours, and everyone sees how the latest run is going, including why it stopped.
 */
const emit = defineEmits<{ finished: [] }>()
const { t, te, locale } = useI18n()

const run = ref<CheckRun | null>(null)
const loaded = ref(false)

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

const reason = (error: string | null) =>
  t(error && te(`fix.run.reasons.${error}`) ? `fix.run.reasons.${error}` : 'fix.run.reasons.other')
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <div class="run" data-test="run">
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
      <p v-else class="small muted" data-test="run-status">
        {{
          t('fix.run.done', {
            date: formatDateTime(run.completedAt, locale),
            n: n(run.listings),
            raised: n(run.raised),
          })
        }}
      </p>
    </template>
    <p v-else-if="loaded" class="muted small">{{ t('fix.run.never') }}</p>
  </div>
</template>

<style scoped>
.run {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 12px;
  align-items: center;
}

.run p {
  margin: 0;
}
</style>
