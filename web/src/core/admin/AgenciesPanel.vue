<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  createAgency,
  listAgencies,
  PRODUCTS,
  setProduct,
  startImpersonation,
  type AdminAgency,
  type Product,
} from '@/api/admin'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import { formatDateTime, formatNumber } from './format'

const { t, locale } = useI18n()
const agencies = ref<AdminAgency[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)

const form = reactive({
  name: '',
  slug: '',
  ownerPhoneNumber: '',
  ownerName: '',
  products: ['fix'] as Product[],
})
const formErrors = ref<Record<string, string>>({})
const saving = ref(false)
const createdNotice = ref(false)

const auth = useAuthStore()
const supportFor = ref<string | null>(null)
const supportReason = ref('')
const supportError = ref<string | null>(null)
const supportBusy = ref(false)

function openSupport(agency: AdminAgency) {
  supportFor.value = agency.id
  supportReason.value = ''
  supportError.value = null
}

async function submitSupport(agency: AdminAgency) {
  supportBusy.value = true
  supportError.value = null
  try {
    auth.setImpersonation(await startImpersonation(agency.id, supportReason.value.trim()))
    supportFor.value = null
  } catch (error) {
    supportError.value = fieldErrorKeys(error).reason ?? errorMessageKey(error)
  } finally {
    supportBusy.value = false
  }
}

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    agencies.value = await listAgencies()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(load)

async function submit() {
  saving.value = true
  formErrors.value = {}
  errorKey.value = null
  createdNotice.value = false
  try {
    await createAgency({ ...form, ownerName: form.ownerName.trim() || undefined })
    Object.assign(form, {
      name: '',
      slug: '',
      ownerPhoneNumber: '',
      ownerName: '',
      products: ['fix'],
    })
    createdNotice.value = true
    await load()
  } catch (error) {
    formErrors.value = fieldErrorKeys(error)
    if (Object.keys(formErrors.value).length === 0) errorKey.value = errorMessageKey(error)
  } finally {
    saving.value = false
  }
}

async function toggle(agency: AdminAgency, product: Product, enabled: boolean) {
  errorKey.value = null
  try {
    await setProduct(agency.id, product, enabled)
    await load()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  }
}
</script>

<template>
  <div class="stack">
    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>
    <p v-if="auth.impersonation" class="notice" data-test="support-started">
      {{
        t('admin.impersonation.started', {
          agency: auth.impersonation.agencyName,
          until: formatDateTime(auth.impersonation.expiresAt, locale),
        })
      }}
    </p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <p v-else-if="agencies.length === 0" class="muted">{{ t('admin.agencies.empty') }}</p>
    <div v-else class="table-wrap card">
      <table class="table" data-test="agencies">
        <thead>
          <tr>
            <th>{{ t('admin.agencies.name') }}</th>
            <th>{{ t('admin.agencies.members') }}</th>
            <th>{{ t('admin.agencies.listings') }}</th>
            <th>{{ t('admin.agencies.findings') }}</th>
            <th v-for="product in PRODUCTS" :key="product">{{ t(`products.${product}`) }}</th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="agency in agencies" :key="agency.id">
            <td>
              <strong>{{ agency.name }}</strong>
              <div class="muted" dir="ltr">{{ agency.slug }}</div>
              <span v-if="agency.status === 'suspended'" class="badge badge-bad">{{
                t('admin.agencies.suspended')
              }}</span>
            </td>
            <td>{{ formatNumber(agency.members, locale) }}</td>
            <td>{{ formatNumber(agency.activeListings, locale) }}</td>
            <td>{{ formatNumber(agency.openFindings, locale) }}</td>
            <td v-for="product in PRODUCTS" :key="product">
              <input
                type="checkbox"
                :checked="agency.products.includes(product)"
                :aria-label="`${agency.name}: ${t(`products.${product}`)}`"
                @change="toggle(agency, product, ($event.target as HTMLInputElement).checked)"
              />
            </td>
            <td>
              <button
                v-if="supportFor !== agency.id && agency.status === 'active'"
                type="button"
                class="btn"
                :data-test="`support-${agency.id}`"
                @click="openSupport(agency)"
              >
                {{ t('admin.impersonation.start') }}
              </button>
              <form
                v-else-if="supportFor === agency.id"
                class="stack support-form"
                novalidate
                data-test="support-form"
                @submit.prevent="submitSupport(agency)"
              >
                <label :for="`support-reason-${agency.id}`">{{
                  t('admin.impersonation.reason')
                }}</label>
                <textarea
                  :id="`support-reason-${agency.id}`"
                  v-model="supportReason"
                  class="input"
                  rows="2"
                  maxlength="500"
                  :aria-invalid="!!supportError"
                ></textarea>
                <p class="hint">{{ t('admin.impersonation.reasonHint') }}</p>
                <p v-if="supportError" class="error-text" role="alert">{{ t(supportError) }}</p>
                <div class="actions">
                  <button class="btn btn-primary" type="submit" :disabled="supportBusy">
                    {{ t('admin.impersonation.startButton') }}
                  </button>
                  <button type="button" class="btn" @click="supportFor = null">
                    {{ t('admin.impersonation.cancel') }}
                  </button>
                </div>
              </form>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <form class="card stack" novalidate data-test="create-agency" @submit.prevent="submit">
      <h2>{{ t('admin.agencies.create') }}</h2>
      <div class="form-grid">
        <div class="field">
          <label for="agency-name">{{ t('admin.agencies.name') }}</label>
          <input
            id="agency-name"
            v-model="form.name"
            class="input"
            :aria-invalid="!!formErrors.name"
          />
          <p v-if="formErrors.name" class="error-text">{{ t(formErrors.name) }}</p>
        </div>
        <div class="field">
          <label for="agency-slug">{{ t('admin.agencies.slug') }}</label>
          <input
            id="agency-slug"
            v-model="form.slug"
            class="input"
            dir="ltr"
            :aria-invalid="!!formErrors.slug"
          />
          <p class="hint">{{ t('admin.agencies.slugHint') }}</p>
          <p v-if="formErrors.slug" class="error-text">{{ t(formErrors.slug) }}</p>
        </div>
        <div class="field">
          <label for="agency-owner-phone">{{ t('admin.agencies.ownerPhone') }}</label>
          <input
            id="agency-owner-phone"
            v-model="form.ownerPhoneNumber"
            class="input"
            type="tel"
            dir="ltr"
            :aria-invalid="!!formErrors.ownerPhoneNumber"
          />
          <p v-if="formErrors.ownerPhoneNumber" class="error-text">
            {{ t(formErrors.ownerPhoneNumber) }}
          </p>
        </div>
        <div class="field">
          <label for="agency-owner-name">{{ t('admin.agencies.ownerName') }}</label>
          <input id="agency-owner-name" v-model="form.ownerName" class="input" />
        </div>
      </div>
      <fieldset class="products">
        <legend>{{ t('admin.agencies.products') }}</legend>
        <label v-for="product in PRODUCTS" :key="product">
          <input v-model="form.products" type="checkbox" :value="product" />
          {{ t(`products.${product}`) }}
        </label>
      </fieldset>
      <div>
        <button class="btn btn-primary" type="submit" :disabled="saving">
          {{ t('admin.agencies.createButton') }}
        </button>
      </div>
      <p v-if="createdNotice" class="notice">{{ t('admin.agencies.created') }}</p>
    </form>
  </div>
</template>

<style scoped>
.products {
  display: flex;
  gap: 1.25rem;
  flex-wrap: wrap;
  border: 0;
  padding: 0;
  margin: 0;
}

.products legend {
  font-weight: 600;
  margin-block-end: 0.5rem;
}

.support-form {
  min-width: 16rem;
}

.actions {
  display: flex;
  gap: 0.5rem;
}

h2 {
  margin: 0;
  font-size: 1.1rem;
}
</style>
