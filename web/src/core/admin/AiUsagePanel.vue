<script setup lang="ts">
import EmptyState from '@/core/components/EmptyState.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { costUsage, setProviderCost, type AiUsage, type CostUsage, type ProviderCost } from '@/api/admin'
import { errorMessageKey } from '@/api/errors'
import { formatDateTime, formatNumber, formatUsd } from '@/core/format'

const { t, locale } = useI18n()
const currentMonth = new Date().toISOString().slice(0, 7)
const month = ref(currentMonth)
const usage = ref<CostUsage | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const activeTab = ref<'ai' | 'providers' | 'signals'>('ai')
const tabs = ['ai', 'providers', 'signals'] as const
const agency = ref('')
const product = ref('')
const editing = ref<string | null>(null)
const amount = ref('')
const saving = ref(false)
const saveError = ref<string | null>(null)
let loadId = 0

const aiRows = computed(() => usage.value?.ai ?? [])
const agencyRows = computed(() => {
  const rows = new Map<string, AiUsage>()
  for (const r of aiRows.value) {
    const row = rows.get(r.agencyId) ?? {
      agencyId: r.agencyId, agencyName: r.agencyName, calls: 0, failed: 0, refused: 0, costUsd: 0,
    }
    row.calls += r.calls
    row.failed += r.failed
    row.refused += r.refused
    row.costUsd += r.costUsd
    rows.set(r.agencyId, row)
  }
  return [...rows.values()].sort((a, b) => b.costUsd - a.costUsd)
})
const products = ['fix', 'studio', 'assistant', 'core'] as const
const productRows = computed(() =>
  products.map((key) => {
    const rows = aiRows.value.filter((r) => (r.product ?? 'core') === key)
    return {
      key,
      calls: rows.reduce((sum, r) => sum + r.calls, 0),
      costUsd: rows.reduce((sum, r) => sum + r.costUsd, 0),
    }
  }),
)
const detailRows = computed(() =>
  aiRows.value.filter((r) =>
    (!agency.value || r.agencyId === agency.value) &&
    (!product.value || (r.product ?? 'core') === product.value),
  ),
)
const estimatedAi = computed(() => aiRows.value.reduce((sum, row) => sum + row.costUsd, 0))
const recordedCount = computed(() => usage.value?.providers.filter((r) => r.amountUsd !== null).length ?? 0)
const actualCost = computed(() => usage.value?.providers.reduce((sum, row) => sum + (row.amountUsd ?? 0), 0) ?? 0)
const totalCalls = computed(() => aiRows.value.reduce((sum, row) => sum + row.calls, 0))
const actualAnthropic = computed(() => usage.value?.providers.find((row) => row.provider === 'anthropic')?.amountUsd)
const estimatedAnthropic = computed(() =>
  aiRows.value.filter((row) => row.provider.toLowerCase() === 'anthropic')
    .reduce((sum, row) => sum + row.costUsd, 0),
)

async function load() {
  const id = ++loadId
  loading.value = true
  errorKey.value = null
  usage.value = null
  agency.value = ''
  product.value = ''
  editing.value = null
  saveError.value = null
  try {
    const result = await costUsage(month.value)
    if (id === loadId) usage.value = result
  } catch (error) {
    if (id === loadId) errorKey.value = errorMessageKey(error)
  } finally {
    if (id === loadId) loading.value = false
  }
}
onMounted(load)

function changeMonth() {
  if (!month.value || month.value < '2000-01' || month.value > currentMonth) {
    month.value = usage.value?.month ?? currentMonth
    return
  }
  void load()
}

function edit(row: ProviderCost) {
  editing.value = row.provider
  amount.value = row.amountUsd === null ? '' : String(row.amountUsd)
  saveError.value = null
}
function cancel() {
  editing.value = null
  saveError.value = null
}
async function save(row: ProviderCost) {
  if (saving.value || !usage.value) return
  const raw = amount.value.trim()
  const value = raw === '' ? null : Number(raw)
  if (value !== null && (!/^\d+(\.\d{1,2})?$/.test(raw) || !Number.isFinite(value) || value < 0 || value > 9999999999.99)) {
    saveError.value = 'validation.out_of_range'
    return
  }
  const selectedMonth = usage.value.month
  saving.value = true
  saveError.value = null
  try {
    const saved = await setProviderCost(selectedMonth, row.provider, value)
    if (usage.value?.month === selectedMonth) {
      usage.value.providers = usage.value.providers.map((r) => r.provider === row.provider ? saved : r)
      editing.value = null
    }
  } catch (error) {
    saveError.value = errorMessageKey(error)
  } finally {
    saving.value = false
  }
}
function metricValue(key: string, value: number) {
  return key === 'studio_upload_bytes'
    ? t('admin.costUsage.mib', { value: formatNumber(Math.round(value / 1048576 * 100) / 100, locale.value) })
    : formatNumber(value, locale.value)
}
</script>

<template>
  <div class="stack">
    <div class="row wrap usage-toolbar">
      <div class="field">
        <label for="usage-month">{{ t('admin.costUsage.month') }}</label>
        <input
          id="usage-month"
          v-model="month"
          type="month"
          min="2000-01"
          :max="currentMonth"
          :disabled="saving"
          data-test="usage-month"
          required
          @change="changeMonth"
        />
      </div>
      <button class="btn" type="button" :disabled="loading || saving || !month" @click="load">
        {{ t('admin.costUsage.refresh') }}
      </button>
      <InfoTip :text="t('admin.costUsage.monthTip')" />
    </div>
    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <template v-else-if="usage">
      <div class="usage-grid">
        <div class="card usage-stat">
          <span class="muted">{{ t('admin.costUsage.estimatedAi') }} <InfoTip :text="t('admin.costUsage.estimateTip')" /></span>
          <strong class="usage-value ltr" data-test="estimated-ai">{{ formatUsd(estimatedAi, locale) }}</strong>
        </div>
        <div class="card usage-stat">
          <span class="muted">{{ t('admin.costUsage.recordedSpend') }} <InfoTip :text="t('admin.costUsage.recordedTip')" /></span>
          <strong class="usage-value ltr" data-test="recorded-spend">{{ recordedCount ? formatUsd(actualCost, locale) : '–' }}</strong>
          <span class="muted">{{ t('admin.costUsage.recordedCount', { count: recordedCount, total: usage.providers.length }) }}</span>
        </div>
        <div class="card usage-stat">
          <span class="muted">{{ t('admin.aiUsage.calls') }} <InfoTip :text="t('admin.costUsage.callsTip')" /></span>
          <strong class="usage-value" data-test="ai-calls">{{ formatNumber(totalCalls, locale) }}</strong>
        </div>
      </div>

      <div class="tabs" role="group" :aria-label="t('admin.costUsage.sections')">
        <button v-for="tab in tabs" :key="tab" class="chip" type="button" :aria-pressed="activeTab === tab" :disabled="saving" :data-test="'usage-tab-' + tab" @click="activeTab = tab">
          {{ t('admin.costUsage.tabs.' + tab) }}
        </button>
      </div>

      <template v-if="activeTab === 'ai'">
      <section class="stack">
        <h2>{{ t('admin.costUsage.byProduct') }}</h2>
        <div class="usage-grid">
          <div v-for="row in productRows" :key="row.key" class="card usage-stat">
            <span class="muted">{{ t('admin.costUsage.products.' + row.key) }}</span>
            <strong class="usage-value ltr">{{ formatUsd(row.costUsd, locale, 4) }}</strong>
            <span class="muted">{{ t('admin.costUsage.callCount', { count: formatNumber(row.calls, locale) }) }}</span>
          </div>
        </div>
      </section>

      <section class="stack">
        <h2>{{ t('admin.costUsage.byAgency') }}</h2>
        <EmptyState v-if="agencyRows.length === 0" icon="chart" :text="t('admin.aiUsage.empty')" />
        <div v-else class="table-wrap card">
          <table class="table stack-on-phone" data-test="ai-usage">
            <thead>
              <tr>
                <th>{{ t('admin.aiUsage.agency') }}</th>
                <th>{{ t('admin.aiUsage.calls') }}</th>
                <th>{{ t('admin.aiUsage.failed') }}</th>
                <th>{{ t('admin.aiUsage.refused') }}</th>
                <th>{{ t('admin.costUsage.estimatedCost') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="row in agencyRows" :key="row.agencyId">
                <td><strong>{{ row.agencyName }}</strong></td>
                <td class="num" :data-label="t('admin.aiUsage.calls')">{{ formatNumber(row.calls, locale) }}</td>
                <td class="num" :data-label="t('admin.aiUsage.failed')">{{ formatNumber(row.failed, locale) }}</td>
                <td class="num" :data-label="t('admin.aiUsage.refused')">{{ formatNumber(row.refused, locale) }}</td>
                <td class="num" :data-label="t('admin.costUsage.estimatedCost')"><span class="ltr">{{ formatUsd(row.costUsd, locale, 4) }}</span></td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>

      <section class="stack">
        <div class="row wrap">
          <h2>{{ t('admin.costUsage.details') }}</h2>
          <InfoTip :text="t('admin.costUsage.detailTip')" />
        </div>
        <div class="row wrap">
          <div class="field">
            <label for="usage-agency">{{ t('admin.aiUsage.agency') }}</label>
            <select id="usage-agency" v-model="agency" data-test="usage-agency">
              <option value="">{{ t('admin.costUsage.allAgencies') }}</option>
              <option v-for="row in agencyRows" :key="row.agencyId" :value="row.agencyId">{{ row.agencyName }}</option>
            </select>
          </div>
          <div class="field">
            <label for="usage-product">{{ t('admin.costUsage.product') }}</label>
            <select id="usage-product" v-model="product" data-test="usage-product">
              <option value="">{{ t('admin.costUsage.allProducts') }}</option>
              <option v-for="key in products" :key="key" :value="key">{{ t('admin.costUsage.products.' + key) }}</option>
            </select>
          </div>
        </div>
        <EmptyState v-if="detailRows.length === 0" icon="chart" :text="t('admin.costUsage.noDetails')" />
        <div v-else class="table-wrap card">
          <table class="table stack-on-phone" data-test="ai-detail">
            <thead>
              <tr>
                <th>{{ t('admin.costUsage.feature') }}</th>
                <th>{{ t('admin.costUsage.model') }}</th>
                <th>{{ t('admin.aiUsage.calls') }}</th>
                <th>{{ t('admin.aiUsage.failed') }}</th>
                <th>{{ t('admin.aiUsage.refused') }}</th>
                <th>{{ t('admin.costUsage.tokens') }}</th>
                <th>{{ t('admin.costUsage.estimatedCost') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="row in detailRows" :key="JSON.stringify([row.agencyId, row.product, row.task, row.provider, row.model, row.batch])">
                <td>
                  <strong><bdi>{{ row.task }}</bdi></strong>
                  <div class="muted">{{ row.agencyName }} · {{ t('admin.costUsage.products.' + (row.product ?? 'core')) }}</div>
                </td>
                <td :data-label="t('admin.costUsage.model')">
                  <bdi>{{ row.model }}</bdi>
                  <div class="muted">{{ row.provider }} · {{ t(row.batch ? 'admin.costUsage.batch' : 'admin.costUsage.standard') }}</div>
                </td>
                <td class="num" :data-label="t('admin.aiUsage.calls')">{{ formatNumber(row.calls, locale) }}</td>
                <td class="num" :data-label="t('admin.aiUsage.failed')">{{ formatNumber(row.failed, locale) }}</td>
                <td class="num" :data-label="t('admin.aiUsage.refused')">{{ formatNumber(row.refused, locale) }}</td>
                <td :data-label="t('admin.costUsage.tokens')" class="token-cell">
                  <div>{{ t('admin.costUsage.inputTokens') }}: {{ formatNumber(row.inputTokens, locale) }}</div>
                  <div>{{ t('admin.costUsage.outputTokens') }}: {{ formatNumber(row.outputTokens, locale) }}</div>
                  <div class="muted">{{ t('admin.costUsage.cacheRead') }}: {{ formatNumber(row.cacheReadTokens, locale) }}</div>
                  <div class="muted">{{ t('admin.costUsage.cacheWrite') }}: {{ formatNumber(row.cacheWriteTokens, locale) }}</div>
                </td>
                <td class="num" :data-label="t('admin.costUsage.estimatedCost')"><span class="ltr">{{ formatUsd(row.costUsd, locale, 4) }}</span></td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>

      </template>
      <section v-else-if="activeTab === 'providers'" class="stack">
        <div class="row wrap">
          <h2>{{ t('admin.costUsage.providersTitle') }}</h2>
          <InfoTip :text="t('admin.costUsage.providersTip')" />
        </div>
        <div class="table-wrap card">
          <table class="table stack-on-phone" data-test="provider-costs">
            <thead>
              <tr>
                <th>{{ t('admin.costUsage.provider') }}</th>
                <th>{{ t('admin.costUsage.actualAmount') }}</th>
                <th>{{ t('admin.costUsage.updated') }}</th>
                <th><span class="muted">{{ t('admin.costUsage.actions') }}</span></th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="row in usage.providers" :key="row.provider" :data-test="'provider-' + row.provider">
                <td><strong>{{ t('admin.costUsage.providers.' + row.provider) }}</strong></td>
                <td :data-label="t('admin.costUsage.actualAmount')">
                  <span v-if="row.amountUsd !== null" class="ltr">{{ formatUsd(row.amountUsd, locale) }}</span>
                  <span v-else class="muted">{{ t('admin.costUsage.notRecorded') }}</span>
                </td>
                <td :data-label="t('admin.costUsage.updated')">{{ formatDateTime(row.updatedAt, locale) }}</td>
                <td>
                  <form v-if="editing === row.provider" class="stack" @submit.prevent="save(row)">
                    <label :for="'actual-' + row.provider">{{ t('admin.costUsage.actualAmount') }}</label>
                    <input
                      :id="'actual-' + row.provider"
                      v-model="amount"
                      inputmode="decimal"
                      dir="ltr"
                      type="text"
                      :disabled="saving"
                      :data-test="'amount-' + row.provider"
                    />
                    <div class="row wrap">
                      <button class="btn btn-primary" type="submit" :disabled="saving">{{ t('admin.costUsage.save') }}</button>
                      <button class="btn" type="button" :disabled="saving" @click="cancel">{{ t('admin.costUsage.cancel') }}</button>
                    </div>
                    <p v-if="saveError" class="error-text" role="alert">{{ t(saveError) }}</p>
                  </form>
                  <button v-else class="btn" type="button" :disabled="saving" :data-test="'edit-' + row.provider" @click="edit(row)">
                    {{ t('admin.costUsage.edit') }}
                  </button>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-if="actualAnthropic !== null && actualAnthropic !== undefined" class="card">
          <div class="row wrap">
            <strong>{{ t('admin.costUsage.anthropicDifference') }}</strong>
            <span class="ltr" data-test="anthropic-difference">{{ formatUsd(actualAnthropic - estimatedAnthropic, locale, 4) }}</span>
            <InfoTip :text="t('admin.costUsage.differenceTip')" />
          </div>
        </div>
      </section>

      <section v-else class="stack">
        <div class="row wrap">
          <h2>{{ t('admin.costUsage.operationalUsage') }}</h2>
          <InfoTip :text="t('admin.costUsage.operationalTip')" />
        </div>
        <div class="usage-grid">
          <div v-for="signal in usage.signals" :key="signal.key" class="card usage-stat">
            <span class="muted">
              {{ t('admin.costUsage.signals.' + signal.key) }}
              <InfoTip :text="t('admin.costUsage.signalTips.' + signal.key)" />
            </span>
            <strong class="usage-value" :data-test="'signal-' + signal.key">{{ metricValue(signal.key, signal.quantity) }}</strong>
          </div>
        </div>
      </section>
    </template>
  </div>
</template>

<style scoped>
.usage-toolbar {
  align-items: flex-end;
}
.usage-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 190px), 1fr));
  gap: 14px;
}
.usage-stat {
  display: grid;
  align-content: start;
  gap: 8px;
}
.usage-value {
  font-size: 1.55rem;
  font-variant-numeric: tabular-nums;
}
.token-cell {
  white-space: nowrap;
}
</style>
