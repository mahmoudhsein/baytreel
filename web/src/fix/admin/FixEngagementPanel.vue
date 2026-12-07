<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  closeEngagement,
  createEngagement,
  getAdminFix,
  updateEngagement,
  type AdminFix,
  type EngagementInput,
} from '@/api/fix'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber, formatUsd } from '@/core/format'
import EngagementStages from '../EngagementStages.vue'

/**
 * A platform admin's view of one agency's Fix cleanup (architecture §5, step 1): the active listing
 * count, the quote from the price table, and the engagement: record what was agreed, change it while
 * it is open, close it (keeping the summary report) or cancel it. Every change is in the agency's
 * audit log.
 */
const props = defineProps<{ agencyId: string; agencyName: string }>()
const emit = defineEmits<{ close: [] }>()
const { t, locale } = useI18n()

const data = ref<AdminFix | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const busy = ref(false)
const editing = ref(false)
const confirming = ref<'close' | 'cancel' | null>(null)

const form = reactive<EngagementInput>({
  scope: '',
  agreedPriceUsd: null,
  includesReRun: false,
  notes: '',
})

function resetForm() {
  const current = data.value?.current
  form.scope = current?.scope ?? t('fix.engagement.defaultScope')
  form.agreedPriceUsd = current?.agreedPriceUsd ?? data.value?.quote.priceUsd ?? null
  form.includesReRun = current?.includesReRun ?? false
  form.notes = current?.notes ?? ''
  fieldErrors.value = {}
}

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    data.value = await getAdminFix(props.agencyId)
    resetForm()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

watch(() => props.agencyId, load, { immediate: true })

const money = (usd: number | null | undefined) =>
  usd == null ? '' : formatUsd(usd, locale.value, 0)
const count = (n: number) => formatNumber(n, locale.value)

const bandLabel = (from: number, upTo: number | null) =>
  upTo == null
    ? t('fix.engagement.bandFrom', { from: count(from) })
    : t('fix.engagement.band', { from: count(from), to: count(upTo) })

const belowMinimum = computed(
  () => !!data.value && data.value.quote.subtotalUsd < data.value.quote.minimumUsd,
)

async function run(action: () => Promise<AdminFix>) {
  busy.value = true
  errorKey.value = null
  fieldErrors.value = {}
  try {
    data.value = await action()
    editing.value = false
    confirming.value = null
    resetForm()
  } catch (error) {
    fieldErrors.value = fieldErrorKeys(error)
    if (Object.keys(fieldErrors.value).length === 0) errorKey.value = errorMessageKey(error)
  } finally {
    busy.value = false
  }
}

function payload(): EngagementInput {
  return {
    scope: form.scope,
    agreedPriceUsd: form.agreedPriceUsd === null ? null : Number(form.agreedPriceUsd),
    includesReRun: form.includesReRun,
    notes: form.notes || undefined,
  }
}

function save() {
  const current = data.value?.current
  void run(() =>
    current
      ? updateEngagement(props.agencyId, current.id, payload())
      : createEngagement(props.agencyId, payload()),
  )
}

function finish(cancel: boolean) {
  const current = data.value?.current
  if (current) void run(() => closeEngagement(props.agencyId, current.id, cancel))
}

function stopEditing() {
  editing.value = false
  resetForm()
}

const showForm = computed(() => !!data.value && (!data.value.current || editing.value))
</script>

<template>
  <section class="card stack panel" data-test="fix-engagement">
    <div class="row">
      <h2 class="spacer">{{ t('fix.engagement.adminTitle', { agency: agencyName }) }}</h2>
      <button type="button" class="btn btn-small btn-ghost" @click="emit('close')">
        {{ t('admin.cancel') }}
      </button>
    </div>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>

    <template v-if="data">
      <div class="facts">
        <div>
          <span class="muted small">{{ t('fix.engagement.activeListings') }}</span>
          <strong class="num" data-test="engagement-active-listings">{{ count(data.activeListings) }}</strong>
        </div>
        <div>
          <span class="muted small">{{ t('fix.engagement.lastSync') }}</span>
          <strong v-if="data.lastCompleteSyncAt">{{
            formatDateTime(data.lastCompleteSyncAt, locale)
          }}</strong>
          <strong v-else class="warn" data-test="engagement-no-sync">{{ t('fix.engagement.noSync') }}</strong>
        </div>
        <div>
          <span class="muted small">{{ t('fix.engagement.quote') }}</span>
          <strong class="num" data-test="engagement-quote">{{ money(data.quote.priceUsd) }}</strong>
        </div>
      </div>

      <details class="quote">
        <summary class="small">{{ t('fix.engagement.howQuoted') }}</summary>
        <table class="table small" data-test="engagement-quote-lines">
          <tbody>
            <tr v-for="line in data.quote.lines" :key="line.from">
              <td>{{ bandLabel(line.from, line.upTo) }}</td>
              <td class="num">
                {{ count(line.listings) }} × {{ formatUsd(line.perListingUsd, locale, 2) }}
              </td>
              <td class="num">{{ formatUsd(line.usd, locale, line.usd % 1 === 0 ? 0 : 2) }}</td>
            </tr>
          </tbody>
        </table>
        <p v-if="belowMinimum" class="hint">
          {{ t('fix.engagement.minimum', { amount: money(data.quote.minimumUsd) }) }}
        </p>
      </details>

      <div v-if="data.current && !editing" class="stack current" data-test="engagement-current">
        <div class="row wrap">
          <strong class="spacer">{{ data.current.scope }}</strong>
          <span class="badge badge-sea">{{ t('fix.engagement.status.agreed') }}</span>
        </div>
        <p class="small">
          {{
            t('fix.engagement.agreedLine', {
              price: money(data.current.agreedPriceUsd),
              quoted: money(data.current.quotedPriceUsd),
              listings: count(data.current.listings),
              date: formatDateTime(data.current.createdAt, locale),
            })
          }}
          <span v-if="data.current.includesReRun"> · {{ t('fix.engagement.reRun') }}</span>
        </p>
        <p v-if="data.current.notes" class="muted small notes">{{ data.current.notes }}</p>
        <EngagementStages :stages="data.current.stages" />
        <div v-if="confirming" class="banner confirm" role="alertdialog">
          <span>{{
            confirming === 'close'
              ? t('fix.engagement.closeConfirm')
              : t('fix.engagement.cancelConfirm')
          }}</span>
          <div class="row wrap">
            <button
              type="button"
              :class="['btn', 'btn-small', confirming === 'close' ? 'btn-ok' : 'btn-danger']"
              :disabled="busy"
              data-test="engagement-confirm-finish"
              @click="finish(confirming === 'cancel')"
            >
              {{ confirming === 'close' ? t('fix.engagement.close') : t('fix.engagement.cancel') }}
            </button>
            <button type="button" class="btn btn-small btn-ghost" @click="confirming = null">
              {{ t('admin.cancel') }}
            </button>
          </div>
        </div>
        <div v-else class="row wrap">
          <button type="button" class="btn btn-small" data-test="engagement-edit" @click="editing = true">
            {{ t('fix.engagement.edit') }}
          </button>
          <button
            type="button"
            class="btn btn-small btn-ok"
            data-test="engagement-close"
            @click="confirming = 'close'"
          >
            <AppIcon name="check" small />{{ t('fix.engagement.close') }}
          </button>
          <button
            type="button"
            class="btn btn-small btn-ghost"
            data-test="engagement-cancel"
            @click="confirming = 'cancel'"
          >
            {{ t('fix.engagement.cancel') }}
          </button>
        </div>
      </div>

      <form
        v-if="showForm"
        class="stack"
        novalidate
        data-test="engagement-form"
        @submit.prevent="save"
      >
        <h3>{{ data.current ? t('fix.engagement.editTitle') : t('fix.engagement.agreeTitle') }}</h3>
        <div class="field">
          <label for="engagement-scope">{{ t('fix.engagement.scope') }}</label>
          <input
            id="engagement-scope"
            v-model="form.scope"
            class="input"
            maxlength="200"
            :aria-invalid="!!fieldErrors.scope"
            data-test="engagement-scope"
          />
          <p v-if="fieldErrors.scope" class="error-text">{{ t(fieldErrors.scope) }}</p>
        </div>
        <div class="field">
          <label for="engagement-price">{{ t('fix.engagement.agreedPrice') }}</label>
          <input
            id="engagement-price"
            v-model.number="form.agreedPriceUsd"
            class="input ltr price-input"
            dir="ltr"
            type="number"
            min="0"
            step="1"
            inputmode="numeric"
            :aria-invalid="!!fieldErrors.agreedPriceUsd"
            data-test="engagement-price"
          />
          <p class="hint">
            {{ t('fix.engagement.priceHint', { quote: money(data.quote.priceUsd) }) }}
          </p>
          <p v-if="fieldErrors.agreedPriceUsd" class="error-text">
            {{ t(fieldErrors.agreedPriceUsd) }}
          </p>
        </div>
        <label class="row check">
          <input v-model="form.includesReRun" type="checkbox" data-test="engagement-re-run" />
          {{ t('fix.engagement.reRunLabel') }}
        </label>
        <div class="field">
          <label for="engagement-notes">{{ t('fix.engagement.notes') }}</label>
          <textarea
            id="engagement-notes"
            v-model="form.notes"
            class="input"
            rows="2"
            maxlength="1000"
            data-test="engagement-notes"
          ></textarea>
          <p v-if="fieldErrors.notes" class="error-text">{{ t(fieldErrors.notes) }}</p>
        </div>
        <div class="row wrap">
          <button class="btn btn-primary" type="submit" :disabled="busy" data-test="engagement-save">
            {{ data.current ? t('fix.engagement.save') : t('fix.engagement.agree') }}
          </button>
          <button v-if="editing" type="button" class="btn" @click="stopEditing">
            {{ t('admin.cancel') }}
          </button>
        </div>
      </form>

      <div v-if="data.past.length" class="stack">
        <h3>{{ t('fix.engagement.past') }}</h3>
        <ul class="past">
          <li v-for="e in data.past" :key="e.id" class="small" :data-test="`past-${e.id}`">
            <strong>{{ e.scope }}</strong>
            · {{ t(`fix.engagement.status.${e.status}`) }} · {{ money(e.agreedPriceUsd) }}
            <span v-if="e.closedAt" class="muted">· {{ formatDateTime(e.closedAt, locale) }}</span>
          </li>
        </ul>
      </div>
    </template>
  </section>
</template>

<style scoped>
.panel h3 {
  margin: 0;
  font-size: 16px;
}

.facts {
  display: flex;
  flex-wrap: wrap;
  gap: 12px 32px;
}

.facts > div {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.facts strong {
  font-size: 18px;
}

.warn {
  color: var(--amber);
}

.quote summary {
  cursor: pointer;
  color: var(--sea);
}

.quote .table {
  margin-block-start: 8px;
}

.current {
  padding: 12px;
  border-radius: 12px;
  background: var(--bg);
}

.current p {
  margin: 0;
}

.notes {
  white-space: pre-line;
}

.confirm {
  flex-direction: column;
  align-items: flex-start;
}

.price-input {
  max-inline-size: 200px;
}

.check {
  gap: 8px;
  align-items: center;
}

.past {
  display: flex;
  flex-direction: column;
  gap: 6px;
  margin: 0;
  padding: 0;
  list-style: none;
}
</style>
