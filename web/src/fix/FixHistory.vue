<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getRecentDecisions, undoBulk, undoDecision, type RecentDecision } from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'

/**
 * The team's latest Fix decisions, newest first, with who and when; a bulk approval is one line.
 * A decision can be undone here until an export carries it (bulk ones by managers and owners).
 */
const emit = defineEmits<{ changed: [] }>()
const { t, te, locale } = useI18n()
const auth = useAuthStore()

const items = ref<RecentDecision[]>([])
const loaded = ref(false)
const busy = ref<string | null>(null)
const errorKey = ref<string | null>(null)

async function reload() {
  try {
    items.value = await getRecentDecisions(15)
    loaded.value = true
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  }
}

onMounted(reload)
defineExpose({ reload })

const checkName = (code: string | null) =>
  !code ? '' : te(`fix.checks.${code}`) ? t(`fix.checks.${code}`) : code.replace(/_/g, ' ')

const keyOf = (item: RecentDecision) => item.batchId ?? item.findingId ?? ''

function canUndo(item: RecentDecision) {
  if (item.exported) return false
  return item.batchId ? auth.canManageAgency : auth.canReview
}

async function undo(item: RecentDecision) {
  busy.value = keyOf(item)
  errorKey.value = null
  try {
    if (item.batchId) await undoBulk(item.batchId)
    else if (item.findingId) await undoDecision(item.findingId)
    await reload()
    emit('changed')
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <aside class="card stack recent" data-test="history">
    <h3 class="row"><AppIcon name="clock" small />{{ t('fix.recent.title') }}</h3>
    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
    <p v-if="loaded && items.length === 0" class="muted small" data-test="history-empty">
      {{ t('fix.recent.empty') }}
    </p>
    <ol v-else class="list">
      <li
        v-for="item in items"
        :key="keyOf(item)"
        :class="item.status"
        :data-test="`decision-${keyOf(item)}`"
      >
        <span class="mark" aria-hidden="true"></span>
        <div class="text">
          <span class="what small">
            <strong>{{
              item.batchId
                ? t('fix.recent.bulk', { n: formatNumber(item.count, locale) })
                : t(`fix.recent.${item.status}`)
            }}</strong>
            · {{ checkName(item.checkCode) }}
            <template v-if="item.listingRef">
              ·
              <RouterLink
                v-if="item.listingId"
                :to="{ name: 'fix-review', params: { id: item.listingId } }"
                class="ref"
                ><bdi class="ltr">{{ item.listingRef }}</bdi></RouterLink
              >
            </template>
          </span>
          <span class="muted small">
            <template v-if="item.decidedByName"
              ><bdi>{{ item.decidedByName }}</bdi> · </template
            >{{ formatDateTime(item.decidedAt, locale) }}
            <template v-if="item.exported"> · {{ t('fix.recent.exported') }}</template>
          </span>
        </div>
        <button
          v-if="canUndo(item)"
          type="button"
          class="btn btn-link small"
          :disabled="busy === keyOf(item)"
          :data-test="`undo-${keyOf(item)}`"
          @click="undo(item)"
        >
          {{ t('fix.recent.undo') }}
        </button>
      </li>
    </ol>
  </aside>
</template>

<style scoped>
.recent h3 {
  gap: 8px;
  align-items: center;
  margin: 0;
  font-size: 16px;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.list li {
  display: flex;
  gap: 10px;
  align-items: flex-start;
  padding-block: 8px;
}

.list li + li {
  border-block-start: 1px solid var(--line2);
}

.mark {
  flex: none;
  inline-size: 3px;
  align-self: stretch;
  border-radius: 2px;
  background: var(--ok);
}

.edited .mark {
  background: var(--sea);
}

.rejected .mark {
  background: var(--slate);
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 2px;
  min-inline-size: 0;
}

.what {
  overflow-wrap: anywhere;
}

.ref {
  font-weight: 600;
}
</style>
