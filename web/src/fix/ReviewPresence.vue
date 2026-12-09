<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { sendPresence, type TeamMember } from '@/api/fix'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Who else has this listing open (architecture §5, step 4). While the page is open it tells the
 * server every 45 seconds, so the team sees who is reviewing what. Anyone may review any listing;
 * this only avoids two people doing the same one.
 */
const props = defineProps<{ listingId: string }>()
const { t } = useI18n()
const auth = useAuthStore()

const HEARTBEAT_MS = 45_000

const reviewing = ref<TeamMember[]>([])

const reviewingText = computed(() => {
  const names = reviewing.value.map((m) => m.name ?? t('fix.comments.someone'))
  if (names.length === 0) return ''
  return t(
    'fix.presence.reviewing',
    { names: names.join(t('fix.presence.separator')) },
    names.length,
  )
})

let timer: ReturnType<typeof setInterval> | undefined

async function beat() {
  // A support view is read-only; it does not say it is there.
  if (auth.currentAgency?.readOnly) return
  try {
    reviewing.value = await sendPresence(props.listingId)
  } catch {
    // Presence is a help; the review works without it.
  }
}

function startHeartbeat() {
  clearInterval(timer)
  reviewing.value = []
  void beat()
  timer = setInterval(beat, HEARTBEAT_MS)
}

watch(() => props.listingId, startHeartbeat, { immediate: true })
onBeforeUnmount(() => clearInterval(timer))
</script>

<template>
  <p v-if="reviewingText" class="small reviewing" data-test="reviewing">
    <span class="dot" aria-hidden="true"></span>{{ reviewingText }}
  </p>
</template>

<style scoped>
.reviewing {
  display: flex;
  gap: 6px;
  align-items: center;
  margin: 0;
  color: var(--sea);
}

.dot {
  inline-size: 8px;
  block-size: 8px;
  border-radius: 50%;
  background: var(--ok);
}
</style>
