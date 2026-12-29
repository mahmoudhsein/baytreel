<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  createExport,
  getExportDownload,
  getExports,
  getPendingExport,
  type ExportFormat,
  type ExportsOverview,
  type PendingFix,
  type PendingFixes,
} from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { openDownload } from '@/core/download'
import { useAuthStore } from '@/core/stores/auth'
import { formatDateTime, formatNumber } from '@/core/format'
import { fieldLabel } from '@/core/listings/findings'
import { displayValue } from '@/core/listings/fieldValues'

/**
 * The Fix export (architecture §5, step 5): approved fixes as a file the agency applies on its
 * website or CRM. Owners and managers create one; everyone in the agency can download.
 */
const { t, te, locale } = useI18n()
const auth = useAuthStore()

const overview = ref<ExportsOverview | null>(null)
/** What Export would carry now: shown before anyone presses it, since an export is final. */
const pending = ref<PendingFixes | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const previewError = ref(false)
const busy = ref(false)
const language = ref(locale.value === 'ar' ? 'ar' : 'en')
const format = ref<ExportFormat>('xlsx')
const byAgent = ref(false)
const downloading = ref<string | null>(null)

/** While a file is being written, look again every few seconds. */
const POLL_MS = 3000
let timer: ReturnType<typeof setTimeout> | undefined

async function load() {
  clearTimeout(timer)
  try {
    ;[overview.value, pending.value] = await Promise.all([
      getExports(),
      getPendingExport().catch(() => null),
    ])
    previewError.value = pending.value === null
    errorKey.value = null
  } catch (error) {
    pending.value = null
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
  if (overview.value?.items.some((e) => e.status === 'pending')) timer = setTimeout(load, POLL_MS)
}

onMounted(load)
onBeforeUnmount(() => clearTimeout(timer))

async function create() {
  busy.value = true
  errorKey.value = null
  try {
    await createExport(
      language.value,
      format.value,
      byAgent.value && !!overview.value?.agentsInRefs,
    )
    await load()
  } catch (error) {
    // Refresh in case another teammate exported first; retain the request's error afterwards.
    await load()
    errorKey.value = errorMessageKey(error)
  } finally {
    busy.value = false
  }
}

async function download(id: string) {
  downloading.value = id
  errorKey.value = null
  try {
    const { url } = await getExportDownload(id)
    openDownload(url)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    downloading.value = null
  }
}

const waiting = computed(() => overview.value?.waiting ?? 0)

/** One line per fix, as the agency will read it in the file. */
function change(fix: PendingFix): { field: string; from?: string; to?: string; text?: string } {
  if (fix.field === 'status' && fix.newValue === 'removed')
    return { field: '', text: t('fix.exports.takeDown') }
  if (!fix.field || fix.newValue == null)
    return { field: fieldLabel(fix.field, t, te), text: t('fix.exports.followUp') }
  return {
    field: fieldLabel(fix.field, t, te),
    from: displayValue(fix.field, fix.oldValue, t, te) || t('listings.emptyValue'),
    to: displayValue(fix.field, fix.newValue, t, te),
  }
}

const more = computed(() => (pending.value ? pending.value.total - pending.value.items.length : 0))

const statusBadge = (status: string) =>
  status === 'ready' ? 'badge-ok' : status === 'failed' ? 'badge-bad' : 'badge-amber'
</script>

<template>
  <div class="stack">
    <p v-if="loading && !overview" class="muted">{{ t('admin.loading') }}</p>
    <template v-else>
      <div class="card stack" data-test="waiting">
        <div>
          <div class="muted small">{{ t('fix.exports.waitingLabel') }}</div>
          <strong class="big num">{{ formatNumber(waiting, locale) }}</strong>
          <span class="muted unit">{{ t('fix.exports.fixes', waiting) }}</span>
        </div>
        <InfoTip :text="t('fix.exports.hint')" />
        <details v-if="pending && pending.items.length" class="pending" open data-test="pending">
          <summary class="small">{{ t('fix.exports.pendingTitle') }}</summary>
          <ul class="pending-list small">
            <li
              v-for="fix in pending.items"
              :key="fix.findingId"
              :data-test="`pending-${fix.findingId}`"
            >
              <RouterLink :to="{ name: 'fix-review', params: { id: fix.listingId } }" class="ref"
                ><bdi dir="ltr">{{ fix.ref || t('listings.untitled') }}</bdi></RouterLink
              >
              <span v-if="change(fix).field" class="muted">{{ change(fix).field }}</span>
              <template v-if="change(fix).text">
                <span>{{ change(fix).text }}</span>
              </template>
              <template v-else>
                <bdi dir="auto" class="from">{{ change(fix).from }}</bdi>
                <AppIcon name="arrow" small flip />
                <bdi dir="auto" class="to">{{ change(fix).to }}</bdi>
              </template>
              <span v-if="fix.status === 'edited'" class="badge">{{ t('fix.review.edited') }}</span>
            </li>
          </ul>
          <p v-if="more > 0" class="muted small">
            {{ t('fix.exports.pendingMore', { n: formatNumber(more, locale) }) }}
          </p>
        </details>
        <div v-if="previewError && waiting > 0" class="row wrap" data-test="preview-error">
          <p class="error-text" role="alert">{{ t('fix.exports.previewError') }}</p>
          <button type="button" class="btn" data-test="retry-preview" @click="load">
            {{ t('fix.exports.retryPreview') }}
          </button>
        </div>
        <div v-if="auth.canReview" class="row wrap actions">
          <select
            v-model="language"
            class="input select"
            :aria-label="t('fix.exports.language')"
            data-test="language"
          >
            <option value="en">{{ t('fix.exports.languages.en') }}</option>
            <option value="ar">{{ t('fix.exports.languages.ar') }}</option>
          </select>
          <div class="chips" role="group" :aria-label="t('fix.exports.format')">
            <button
              v-for="f in ['xlsx', 'csv'] as const"
              :key="f"
              type="button"
              class="chip"
              :aria-pressed="format === f"
              :data-test="`format-${f}`"
              @click="format = f"
            >
              {{ f.toUpperCase() }}
            </button>
          </div>
          <label v-if="overview?.agentsInRefs" class="row small by-agent">
            <input v-model="byAgent" type="checkbox" data-test="by-agent" />{{
              t('fix.exports.byAgent')
            }}
          </label>
          <button
            type="button"
            class="btn btn-primary"
            :disabled="busy || waiting === 0 || !pending"
            data-test="create"
            @click="create"
          >
            <AppIcon name="download" small />{{
              t('fix.exports.create', { n: formatNumber(waiting, locale) }, waiting)
            }}
          </button>
        </div>
        <p v-else class="muted small" data-test="read-only">
          {{ t('fix.exports.readOnly') }}
        </p>
      </div>

      <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>

      <h2>{{ t('fix.exports.history') }}</h2>
      <EmptyState
        v-if="!overview?.items.length"
        icon="download"
        :text="t('fix.exports.none')"
        data-test="none"
      />
      <ul v-else class="card list" data-test="exports">
        <li v-for="item in overview.items" :key="item.id" :data-test="`export-${item.id}`">
          <span class="text">
            <strong>{{ formatDateTime(item.requestedAt, locale) }}</strong>
            <span class="muted small">
              {{ t('fix.exports.rows', { n: formatNumber(item.rows, locale) }, item.rows) }}
              · {{ t(`fix.exports.languages.${item.language}`) }}
              <template v-if="item.format"> · {{ item.format.toUpperCase() }}</template>
              <template v-if="item.byAgent"> · {{ t('fix.exports.perAgent') }}</template>
              <template v-if="item.live">
                ·
                <RouterLink :to="{ name: 'fix-live' }" class="live" data-test="live">{{
                  t('fix.exports.live', { n: formatNumber(item.live, locale) })
                }}</RouterLink>
              </template>
              <template v-if="item.requestedByName"> · {{ item.requestedByName }}</template>
            </span>
            <span v-if="item.status === 'failed'" class="muted small" data-test="failed-hint">
              {{ t('fix.exports.failedHint') }}
            </span>
          </span>
          <span :class="['badge', statusBadge(item.status)]" data-test="status">{{
            t(`fix.exports.status.${item.status}`)
          }}</span>
          <button
            v-if="item.status === 'ready'"
            type="button"
            class="btn"
            :disabled="downloading === item.id"
            data-test="download"
            @click="download(item.id)"
          >
            <AppIcon name="download" small />{{
              t('fix.exports.downloadAs', {
                format: item.byAgent ? 'ZIP' : (item.format ?? 'csv').toUpperCase(),
              })
            }}
          </button>
        </li>
      </ul>
    </template>
  </div>
</template>

<style scoped>
.by-agent {
  gap: 6px;
  align-items: center;
}

.live {
  color: var(--ok);
}

.pending summary {
  cursor: pointer;
  font-weight: 600;
}

.pending-list {
  display: grid;
  gap: 6px;
  margin: 8px 0 0;
  padding: 0;
  list-style: none;
}

.pending-list li {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px 8px;
  padding-block: 4px;
  border-block-start: 1px solid var(--line);
}

.pending-list .ref {
  font-weight: 600;
}

.pending-list .from {
  color: var(--soft);
  text-decoration: line-through;
}

.pending-list .to {
  font-weight: 600;
}

.back {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  align-self: flex-start;
  color: var(--sea);
  text-decoration: none;
}

.big {
  font-size: 24px;
}

.unit {
  margin-inline-start: 6px;
}

.actions {
  gap: 8px;
}

.select {
  inline-size: auto;
  min-height: 44px;
  padding-block: 6px;
  font-size: 15px;
}

.list {
  margin: 0;
  padding: 4px 12px;
  list-style: none;
}

.list li {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 12px 0;
}

.list li + li {
  border-block-start: 1px solid var(--line);
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 2px;
  min-inline-size: 0;
}

.text strong {
  font-weight: 600;
}
</style>
