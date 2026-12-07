<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getEngagement, getReport, type FixEngagement, type FixReport } from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import BackLink from '@/core/components/BackLink.vue'
import { formatDateTime, formatNumber } from '@/core/format'
import { fieldLabel } from '@/core/listings/findings'
import { useAuthStore } from '@/core/stores/auth'
import { fixValue } from './fixValue'

/**
 * The summary report that closes a cleanup (architecture §5, step 6): what the checks found, what the
 * team fixed or kept, what was exported and what the site shows now, by check, with real before and
 * after examples. Made to be printed or saved as PDF from the browser.
 */
const { t, te, locale } = useI18n()
const auth = useAuthStore()

const report = ref<FixReport | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
/** A closed cleanup: its report as it stood then, unless the reader asks for today's numbers. */
const closed = ref<FixEngagement | null>(null)
const showLive = ref(false)

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    const [live, engagement] = await Promise.all([
      getReport(),
      getEngagement().catch(() => ({ current: null })),
    ])
    closed.value = engagement.current?.closingReport ? engagement.current : null
    report.value = closed.value && !showLive.value ? closed.value.closingReport : live
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(load)

function toggleLive() {
  showLive.value = !showLive.value
  void load()
}

const n = (value: number) => formatNumber(value, locale.value)
const checkName = (code: string) =>
  te(`fix.checks.${code}`) ? t(`fix.checks.${code}`) : code.replace(/_/g, ' ')

const tiles = computed(() => {
  const r = report.value?.totals
  if (!r) return []
  return [
    { key: 'checked', value: r.listingsChecked },
    { key: 'found', value: r.found },
    { key: 'fixed', value: r.fixed },
    { key: 'kept', value: r.kept },
    { key: 'exported', value: r.exported },
    { key: 'live', value: r.live, ok: true },
  ]
})

function print() {
  window.print()
}
</script>

<template>
  <div class="stack report">
    <div class="row wrap no-print">
      <BackLink :to="{ name: 'fix-queue' }" :label="t('fix.review.backToQueue')" />
      <span class="spacer"></span>
      <button v-if="report" type="button" class="btn btn-small" data-test="print" @click="print">
        <AppIcon name="download" small />{{ t('fix.report.print') }}
      </button>
    </div>

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading" class="muted">{{ t('admin.loading') }}</p>

    <template v-if="report">
      <header class="card head">
        <p class="eyebrow">BaytReel Fix</p>
        <h2 class="headline">{{ t('fix.report.headline') }}</h2>
        <p class="muted small" data-test="meta">
          <template v-if="auth.currentAgency">{{ auth.currentAgency.name }} · </template>
          <template v-if="closed && !showLive">
            {{ closed.scope }} ·
            {{ t('fix.report.closedOn', { when: formatDateTime(closed.closedAt, locale) }) }}
          </template>
          <template v-else>{{
            t('fix.report.generated', { when: formatDateTime(report.generatedAt, locale) })
          }}</template>
          <template v-if="report.lastExportAt">
            ·
            {{ t('fix.report.lastExport', { when: formatDateTime(report.lastExportAt, locale) }) }}
          </template>
        </p>
        <p v-if="closed" class="small no-print">
          <button type="button" class="btn-link" data-test="toggle-live" @click="toggleLive">
            {{ showLive ? t('fix.report.showClosing') : t('fix.report.showToday') }}
          </button>
        </p>
        <dl class="tiles" data-test="tiles">
          <div v-for="tile in tiles" :key="tile.key">
            <dt>{{ t(`fix.report.tiles.${tile.key}`) }}</dt>
            <dd :class="['num', { ok: tile.ok }]">{{ n(tile.value) }}</dd>
          </div>
        </dl>
        <p class="small summary" data-test="summary">
          {{
            t('fix.report.sentence', {
              listings: n(report.totals.listingsWithFindings),
              fixed: n(report.totals.fixed),
              live: n(report.totals.live),
            })
          }}
          <template v-if="report.totals.removals > 0">
            {{ t('fix.report.removals', { n: n(report.totals.removals) }, report.totals.removals) }}
          </template>
          <template v-if="report.totals.open > 0">
            {{ t('fix.report.openLeft', { n: n(report.totals.open) }, report.totals.open) }}
          </template>
        </p>
      </header>

      <section class="card">
        <h3>{{ t('fix.report.byCheck') }}</h3>
        <p v-if="report.checks.length === 0" class="muted" data-test="no-checks">
          {{ t('fix.report.nothing') }}
        </p>
        <div v-else class="table-wrap">
          <table class="table checks" data-test="checks">
            <thead>
              <tr>
                <th>{{ t('fix.report.columns.check') }}</th>
                <th>{{ t('fix.report.columns.found') }}</th>
                <th>{{ t('fix.report.columns.fixed') }}</th>
                <th>{{ t('fix.report.columns.kept') }}</th>
                <th>{{ t('fix.report.columns.exported') }}</th>
                <th>{{ t('fix.report.columns.live') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr
                v-for="c in report.checks"
                :key="`${c.checkCode}-${c.kind}`"
                :data-test="`check-${c.checkCode}`"
              >
                <td :data-label="t('fix.report.columns.check')">
                  {{ checkName(c.checkCode) }}
                  <span :class="['badge', `kind-${c.kind}`]">{{
                    t(`findings.kinds.${c.kind}`)
                  }}</span>
                </td>
                <td :data-label="t('fix.report.columns.found')" class="num">{{ n(c.found) }}</td>
                <td :data-label="t('fix.report.columns.fixed')" class="num">{{ n(c.fixed) }}</td>
                <td :data-label="t('fix.report.columns.kept')" class="num">{{ n(c.kept) }}</td>
                <td :data-label="t('fix.report.columns.exported')" class="num">
                  {{ n(c.exported) }}
                </td>
                <td :data-label="t('fix.report.columns.live')" class="num">{{ n(c.live) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>

      <section v-if="report.examples.length > 0" class="card">
        <h3>{{ t('fix.report.examples') }}</h3>
        <div class="examples">
          <article v-for="(e, i) in report.examples" :key="i" class="example" data-test="example">
            <div class="row wrap small muted">
              <bdi class="ref">{{ e.listingRef ?? '–' }}</bdi>
              <span>· {{ checkName(e.checkCode) }} · {{ fieldLabel(e.field, t, te) }}</span>
              <span class="spacer"></span>
              <span v-if="e.live" class="badge badge-ok">{{ t('fix.report.liveBadge') }}</span>
            </div>
            <p class="before">
              <span class="tag">{{ t('fix.report.before') }}</span>
              <del class="value" dir="auto">{{ fixValue(e.field, e.before, t, te, locale) }}</del>
            </p>
            <p class="after">
              <span class="tag">{{ t('fix.report.after') }}</span>
              <span class="value" dir="auto">{{ fixValue(e.field, e.after, t, te, locale) }}</span>
            </p>
          </article>
        </div>
      </section>

      <p class="small muted">{{ t('fix.report.footnote') }}</p>
    </template>
  </div>
</template>

<style scoped>
.head {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.eyebrow {
  margin: 0;
  color: var(--sea);
  font-size: 13px;
  font-weight: 600;
  letter-spacing: 0.04em;
  text-transform: uppercase;
}

.headline {
  margin: 0;
  font-size: clamp(22px, 3.2vw, 30px);
  line-height: 1.2;
}

.tiles {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px 20px;
  margin: 6px 0 0;
  padding-block: 14px;
  border-block: 1px solid var(--line);
}

@media (min-width: 720px) {
  .tiles {
    grid-template-columns: repeat(6, minmax(0, 1fr));
  }
}

.tiles dt {
  color: var(--soft);
  font-size: 14px;
}

.tiles dd {
  margin: 2px 0 0;
  font-size: clamp(22px, 2.6vw, 28px);
  font-weight: 700;
  line-height: 1.1;
}

.tiles dd.ok {
  color: var(--ok);
}

.summary {
  margin: 0;
}

h3 {
  margin: 0 0 10px;
  font-size: 17px;
}

.badge {
  margin-inline-start: 6px;
}

.kind-confirmed {
  background: var(--sea);
  color: var(--on-sea);
}

.kind-likely {
  background: var(--amber-tint);
  color: var(--amber);
}

.kind-verify {
  border: 1px solid var(--line);
  background: transparent;
  color: var(--soft);
}

.examples {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 10px;
}

@media (min-width: 820px) {
  .examples {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

.example {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  break-inside: avoid;
}

.ref {
  font-variant-numeric: tabular-nums;
  font-weight: 600;
  color: var(--ink);
}

.before,
.after {
  margin: 0;
  padding: 8px 10px;
  border-radius: var(--radius-sm);
  overflow-wrap: anywhere;
}

.before {
  background: var(--coral-tint);
}

.before del {
  text-decoration-color: var(--coral);
}

.after {
  background: var(--ok-tint);
}

.value {
  display: block;
}

/* Phones: the check name above, its five numbers in one row below. */
@media (max-width: 619px) {
  .checks thead th:first-child {
    display: none;
  }

  .checks tr {
    display: grid;
    grid-template-columns: repeat(5, minmax(0, 1fr));
  }

  .checks td:first-child {
    grid-column: 1 / -1;
    padding-block-end: 0;
    border: 0;
  }

  .checks thead tr th {
    padding-inline: 4px;
    font-size: 12px;
  }

  .checks td.num {
    padding-inline: 4px;
  }
}

.tag {
  display: block;
  color: var(--soft);
  font-size: 12px;
}
</style>
