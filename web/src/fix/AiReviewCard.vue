<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getAiReview, startAiReview, type AiReviewRun } from '@/api/fix'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'

/**
 * The AI review (architecture §4.8, check 2): managers start it for all changed listings or a
 * sample; everyone sees how the latest one is going. Its findings arrive in the queue as "likely".
 */
const emit = defineEmits<{ finished: [] }>()
const { t, te, locale } = useI18n()
const auth = useAuthStore()

const run = ref<AiReviewRun | null>(null)
const loaded = ref(false)
const limit = ref<number | ''>('')
const busy = ref(false)
const errorKey = ref<string | null>(null)

const running = computed(() => run.value?.status === 'queued' || run.value?.status === 'submitted')
let timer: ReturnType<typeof setInterval> | undefined

async function load() {
  try {
    const wasRunning = running.value
    run.value = (await getAiReview()).latest
    loaded.value = true
    if (wasRunning && !running.value) emit('finished')
  } catch {
    // A help on top of the queue; the queue still works without it.
  }
}

onMounted(async () => {
  await load()
  // The AI answers within hours: look again every minute while a review runs.
  timer = setInterval(() => {
    if (running.value) void load()
  }, 60_000)
})
onBeforeUnmount(() => clearInterval(timer))

async function start() {
  busy.value = true
  errorKey.value = null
  try {
    run.value = await startAiReview(limit.value === '' ? null : limit.value)
  } catch (error) {
    errorKey.value = fieldErrorKeys(error).limit ?? errorMessageKey(error)
  } finally {
    busy.value = false
  }
}

const reason = (error: string | null) =>
  t(
    error && te(`fix.aiReview.reasons.${error}`)
      ? `fix.aiReview.reasons.${error}`
      : 'fix.aiReview.reasons.other',
  )
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <div class="card stack ai-review" data-test="ai-review">
    <h2><AppIcon name="sparkle" />{{ t('fix.aiReview.title') }}</h2>
    <p class="muted small">{{ t('fix.aiReview.body') }}</p>

    <template v-if="run">
      <p v-if="run.status === 'queued'" class="small" data-test="ai-review-status">
        {{ t('fix.aiReview.queued') }}
      </p>
      <p v-else-if="run.status === 'submitted'" class="small" data-test="ai-review-status">
        {{ t('fix.aiReview.submitted', { n: n(run.listings) }) }}
      </p>
      <p v-else-if="run.status === 'failed'" class="small error-text" data-test="ai-review-status">
        {{ t('fix.aiReview.failed', { reason: reason(run.error) }) }}
      </p>
      <template v-else>
        <p class="small" data-test="ai-review-status">
          {{
            t('fix.aiReview.done', {
              date: formatDateTime(run.completedAt, locale),
              n: n(run.listings),
              raised: n(run.raised),
            })
          }}
        </p>
        <p v-if="run.unchanged" class="muted small">
          {{ t('fix.aiReview.unchanged', { n: n(run.unchanged) }) }}
        </p>
        <p v-if="run.failed" class="muted small">
          {{ t('fix.aiReview.noAnswer', { n: n(run.failed) }) }}
        </p>
      </template>
    </template>
    <p v-else-if="loaded" class="muted small">{{ t('fix.aiReview.never') }}</p>

    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
    <div v-if="auth.canManageAgency && !running" class="row wrap start">
      <label class="small">
        {{ t('fix.aiReview.limit') }}
        <input
          v-model.number="limit"
          type="number"
          min="1"
          class="input limit num"
          :placeholder="t('fix.aiReview.limitAll')"
          data-test="ai-review-limit"
        />
      </label>
      <button
        type="button"
        class="btn btn-small btn-primary"
        :disabled="busy"
        data-test="ai-review-start"
        @click="start"
      >
        {{ t('fix.aiReview.start') }}
      </button>
    </div>
  </div>
</template>

<style scoped>
.ai-review h2 {
  margin: 0;
}

.start {
  align-items: end;
  gap: 10px;
}

.start label {
  display: grid;
  gap: 4px;
}

.limit {
  inline-size: 120px;
}
</style>
