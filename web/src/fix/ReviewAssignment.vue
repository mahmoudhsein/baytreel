<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  assignListing,
  getAssignment,
  sendPresence,
  type ListingAssignment,
  type TeamMember,
} from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Who reviews this listing and who else has it open (architecture §5, step 4). Agents take a listing
 * nobody has or let go of their own; managers give it to anyone who may decide. While the page is
 * open it tells the server every 45 seconds, so the team sees who is reviewing what.
 */
const props = defineProps<{ listingId: string }>()
const { t } = useI18n()
const auth = useAuthStore()

const HEARTBEAT_MS = 45_000

const assignment = ref<ListingAssignment | null>(null)
const reviewing = ref<TeamMember[]>([])
const busy = ref(false)
const errorKey = ref<string | null>(null)

const myId = computed(() => auth.me?.id ?? null)
const mine = computed(() => !!myId.value && assignment.value?.assignedToUserId === myId.value)
const free = computed(() => !!assignment.value && !assignment.value.assignedToUserId)
const canAssignOthers = computed(() => auth.canManageAgency && auth.canReview)
const canTake = computed(
  () =>
    auth.canReview &&
    !canAssignOthers.value &&
    free.value &&
    !!assignment.value?.candidates.some((c) => c.userId === myId.value),
)
const canLetGo = computed(() => auth.canReview && !canAssignOthers.value && mine.value)

const status = computed(() => {
  const a = assignment.value
  if (!a) return ''
  if (!a.assignedToUserId) return t('fix.assignment.nobody')
  if (mine.value) return t('fix.assignment.you')
  return t('fix.assignment.to', { name: a.assignedToName ?? t('fix.comments.someone') })
})

const reviewingText = computed(() => {
  const names = reviewing.value.map((m) => m.name ?? t('fix.comments.someone'))
  if (names.length === 0) return ''
  return t(
    'fix.assignment.reviewing',
    { names: names.join(t('fix.assignment.separator')) },
    names.length,
  )
})

async function load() {
  errorKey.value = null
  try {
    assignment.value = await getAssignment(props.listingId)
    reviewing.value = assignment.value.reviewing
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  }
}

let timer: ReturnType<typeof setInterval> | undefined

async function beat() {
  // A support view is read-only; it shows who is there without saying it is there itself.
  if (auth.currentAgency?.readOnly) return
  try {
    reviewing.value = await sendPresence(props.listingId)
  } catch {
    // Presence is a help; the review works without it.
  }
}

function startHeartbeat() {
  clearInterval(timer)
  void beat()
  timer = setInterval(beat, HEARTBEAT_MS)
}

watch(
  () => props.listingId,
  () => {
    void load()
    startHeartbeat()
  },
  { immediate: true },
)
onBeforeUnmount(() => clearInterval(timer))

async function assign(userId: string | null) {
  busy.value = true
  errorKey.value = null
  try {
    assignment.value = await assignListing(props.listingId, userId)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
    await load()
  } finally {
    busy.value = false
  }
}

function onPick(event: Event) {
  const value = (event.target as HTMLSelectElement).value
  void assign(value || null)
}
</script>

<template>
  <div class="assignment stack" data-test="assignment">
    <div class="row wrap line">
      <AppIcon name="users" small />
      <span v-if="!canAssignOthers" class="small" data-test="assigned-to">{{ status }}</span>
      <label v-else-if="assignment" class="small pick">
        {{ t('fix.assignment.label') }}
        <select
          class="input select"
          :value="assignment.assignedToUserId ?? ''"
          :disabled="busy"
          data-test="assign-select"
          @change="onPick"
        >
          <option value="">{{ t('fix.assignment.nobody') }}</option>
          <option v-for="c in assignment.candidates" :key="c.userId" :value="c.userId">
            {{ c.userId === myId ? t('fix.assignment.me') : (c.name ?? t('fix.comments.someone')) }}
          </option>
        </select>
      </label>
      <button
        v-if="canTake"
        type="button"
        class="btn btn-small"
        :disabled="busy"
        data-test="take"
        @click="assign(myId)"
      >
        {{ t('fix.assignment.take') }}
      </button>
      <button
        v-if="canLetGo"
        type="button"
        class="btn btn-small btn-ghost"
        :disabled="busy"
        data-test="let-go"
        @click="assign(null)"
      >
        {{ t('fix.assignment.letGo') }}
      </button>
    </div>
    <p v-if="reviewingText" class="small reviewing" data-test="reviewing">
      <span class="dot" aria-hidden="true"></span>{{ reviewingText }}
    </p>
    <p v-if="errorKey" class="error-text small" role="alert">{{ t(errorKey) }}</p>
  </div>
</template>

<style scoped>
.assignment {
  gap: 4px;
}

.line {
  gap: 8px;
  align-items: center;
  color: var(--soft);
}

.pick {
  display: inline-flex;
  gap: 8px;
  align-items: center;
}

.select {
  inline-size: auto;
  min-height: 34px;
  padding-block: 4px;
  font-size: 14px;
}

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
