<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { listAgencySources, syncAgencySource, type AgencySource } from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Reads the agency's own sources again (architecture §4.5), for staff. Only a source that is switched on and either
 * agreed by the agency (permission on file) or a file the agency gave us. The rule checks and the review of changed
 * listings follow by themselves when a sync finishes. Shows that it is working, and why when it can't.
 */
const emit = defineEmits<{ finished: [] }>()
const { t } = useI18n()
const auth = useAuthStore()

const sources = ref<AgencySource[]>([])
const starting = ref(false)
const errorKey = ref<string | null>(null)
let timer: ReturnType<typeof setInterval> | undefined

// A website or API source is read only with the agency's permission on file; a file source is the agency's own upload,
// so it only needs its file.
const eligible = computed(() =>
  sources.value.filter(
    (s) => s.enabled && (s.kind === 'file' ? !!s.fileUploadedAt : s.permissionOnFile),
  ),
)
const syncing = computed(() => starting.value || eligible.value.some((s) => s.syncing))

async function load() {
  try {
    const was = eligible.value.some((s) => s.syncing)
    const list = await listAgencySources()
    sources.value = Array.isArray(list) ? list : []
    const now = eligible.value.some((s) => s.syncing)
    if (now && !timer) timer = setInterval(() => void load(), 4000)
    if (!now && timer) {
      clearInterval(timer)
      timer = undefined
    }
    if (was && !now) emit('finished')
  } catch {
    // The page works without the button.
  }
}

onMounted(() => {
  if (auth.canReview) void load()
})
onBeforeUnmount(() => clearInterval(timer))

async function start() {
  starting.value = true
  errorKey.value = null
  try {
    for (const source of eligible.value) {
      try {
        await syncAgencySource(source.id)
      } catch (error) {
        // Already queued or running is what the button is for; anything else is shown.
        const key = errorMessageKey(error)
        if (key !== 'errors.sync_already_queued') throw error
      }
    }
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  }
  // The job shows as queued within a moment; from here the poll tells when it is done.
  await load()
  if (!eligible.value.some((s) => s.syncing) && !errorKey.value) emit('finished')
  starting.value = false
}
</script>

<template>
  <span v-if="auth.canReview && eligible.length > 0" class="sync" data-test="sync">
    <button
      type="button"
      class="btn btn-small btn-primary"
      :disabled="syncing"
      :aria-busy="syncing"
      data-test="sync-start"
      @click="start"
    >
      <AppIcon name="swap" small />{{ syncing ? t('listings.syncing') : t('listings.sync') }}
    </button>
    <span v-if="errorKey" class="error-text small" role="alert" data-test="sync-error">{{
      t(errorKey)
    }}</span>
  </span>
</template>

<style scoped>
.sync {
  display: inline-flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}
</style>
