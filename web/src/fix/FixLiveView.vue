<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getVerification, type LiveCheck, type VerificationList } from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import BackLink from '@/core/components/BackLink.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime } from '@/core/format'
import { fieldLabel } from '@/core/listings/findings'
import LiveCard from './LiveCard.vue'
import { fixValue } from './fixValue'

/**
 * Exported fixes against the agency's site (architecture §5, step 6): the ones not live yet first, so
 * the team can chase them, then the live ones and the ones a sync can't compare.
 */
const { t, te, locale } = useI18n()

const status = ref<LiveCheck>('not_live')
const data = ref<VerificationList | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)

const statuses: LiveCheck[] = ['not_live', 'live', 'cannot_check']

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    data.value = await getVerification(status.value)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(load)

function pick(next: LiveCheck) {
  if (status.value === next) return
  status.value = next
  void load()
}

const checkName = (code: string | null) =>
  !code ? '' : te(`fix.checks.${code}`) ? t(`fix.checks.${code}`) : code.replace(/_/g, ' ')

const shown = (field: string | null, value: string | null) =>
  fixValue(field, value, t, te, locale.value)

/** A fix approved without a value (a missing detail, a follow-up) counts once the field holds something new. */
const approved = (field: string | null, value: string | null) =>
  value === null && field !== null && field !== 'status'
    ? t('fix.live.anyValue')
    : shown(field, value)
</script>

<template>
  <div class="stack">
    <BackLink :to="{ name: 'fix-queue' }" :label="t('fix.queue.title')" />
    <InfoTip :text="t('fix.live.hint')" />

    <LiveCard
      v-if="data && data.summary.exported > 0"
      :summary="data.summary"
      hide-link
      class="summary"
    />

    <div class="chips" role="group" :aria-label="t('fix.live.title')">
      <button
        v-for="s in statuses"
        :key="s"
        type="button"
        class="chip"
        :aria-pressed="status === s"
        :data-test="`status-${s}`"
        @click="pick(s)"
      >
        {{ t(`fix.live.tabs.${s}`) }}
      </button>
    </div>

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading && !data" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState
      v-else-if="data && data.items.length === 0"
      class="card"
      :icon="status === 'not_live' ? 'check' : 'globe'"
      :text="
        data.summary.exported === 0 ? t('fix.live.nothingExported') : t(`fix.live.empty.${status}`)
      "
      data-test="empty"
    />
    <div v-else-if="data" class="card table-wrap" :class="{ dim: loading }">
      <table class="table stack-on-phone" data-test="fixes">
        <thead>
          <tr>
            <th>{{ t('fix.live.columns.listing') }}</th>
            <th>{{ t('fix.live.columns.change') }}</th>
            <th>{{ t('fix.live.columns.approved') }}</th>
            <th>{{ t('fix.live.columns.now') }}</th>
            <th>{{ t('fix.live.columns.exported') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="item in data.items" :key="item.findingId" :data-test="`fix-${item.findingId}`">
            <td :data-label="t('fix.live.columns.listing')">
              <span class="ref-cell">
                <RouterLink :to="{ name: 'listing', params: { id: item.listingId } }" class="ref">
                  <bdi>{{ item.listingRef ?? '–' }}</bdi>
                </RouterLink>
                <a
                  v-if="item.listingUrl"
                  :href="item.listingUrl"
                  target="_blank"
                  rel="noopener noreferrer"
                  class="site"
                  :aria-label="t('fix.live.openSite')"
                  :title="t('fix.live.openSite')"
                  ><AppIcon name="link" small
                /></a>
              </span>
            </td>
            <td :data-label="t('fix.live.columns.change')">
              {{ checkName(item.checkCode) }}
              <span v-if="item.field && item.field !== 'status'" class="muted small">
                · {{ fieldLabel(item.field, t, te) }}</span
              >
            </td>
            <td :data-label="t('fix.live.columns.approved')" dir="auto" class="value">
              {{ approved(item.field, item.newValue) }}
            </td>
            <td :data-label="t('fix.live.columns.now')" dir="auto" class="value">
              <template v-if="item.field === 'status'">{{
                item.liveCheck === 'live' ? t('fix.live.gone') : t('fix.live.stillOnSite')
              }}</template>
              <template v-else>{{ shown(item.field, item.currentValue) }}</template>
            </td>
            <td :data-label="t('fix.live.columns.exported')" class="small muted">
              {{ formatDateTime(item.exportedAt, locale) }}
            </td>
          </tr>
        </tbody>
      </table>
      <p v-if="data.items.length >= 100" class="small muted more">{{ t('fix.live.first100') }}</p>
    </div>
  </div>
</template>

<style scoped>
.summary {
  margin: 0;
}

.dim {
  opacity: 0.55;
}

.ref-cell {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}

.ref {
  font-variant-numeric: tabular-nums;
  font-weight: 600;
}

.site {
  display: inline-flex;
  color: var(--soft);
}

.value {
  max-inline-size: 280px;
  overflow-wrap: anywhere;
}

.more {
  margin: 8px 0 0;
}
</style>
