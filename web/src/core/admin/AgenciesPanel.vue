<script setup lang="ts">
import EmptyState from '@/core/components/EmptyState.vue'
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  createAgency,
  deleteAgency,
  listAgencies,
  PRODUCTS,
  setProduct,
  startImpersonation,
  type AdminAgency,
  type Product,
} from '@/api/admin'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber } from '@/core/format'
import FixEngagementPanel from '@/fix/admin/FixEngagementPanel.vue'
import WhatsAppPanel from '@/assistant/admin/WhatsAppPanel.vue'
import AgencyUsersPanel from './AgencyUsersPanel.vue'

const { t, locale } = useI18n()
const agencies = ref<AdminAgency[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)

const form = reactive({
  name: '',
  slug: '',
  maxUsers: '' as string | number,
  products: ['fix'] as Product[],
})
const formErrors = ref<Record<string, string>>({})
const saving = ref(false)
/** The new agency's name and code, to pass on to its people. */
const createdNotice = ref<{ name: string; code: string | null } | null>(null)
/** The new-agency form stays closed until asked for, so the page leads with the agencies. */
const creating = ref(false)

function openCreate() {
  createdNotice.value = null
  formErrors.value = {}
  creating.value = true
}

const auth = useAuthStore()
const supportFor = ref<string | null>(null)
const supportReason = ref('')
const supportError = ref<string | null>(null)
const supportBusy = ref(false)
const supportAgency = computed(() => agencies.value.find((a) => a.id === supportFor.value) ?? null)

/** The agency whose Fix cleanup (quote and engagement) is open below the table. */
const fixFor = ref<string | null>(null)
const fixAgency = computed(() => agencies.value.find((a) => a.id === fixFor.value) ?? null)

function openFix(agency: AdminAgency) {
  fixFor.value = fixFor.value === agency.id ? null : agency.id
  waFor.value = null
  usersFor.value = null
  supportFor.value = null
  deletingId.value = null
}

/** The agency whose WhatsApp (Meta) setup is open below the table. */
const waFor = ref<string | null>(null)
const waAgency = computed(() => agencies.value.find((a) => a.id === waFor.value) ?? null)

function openWhatsApp(agency: AdminAgency) {
  waFor.value = waFor.value === agency.id ? null : agency.id
  fixFor.value = null
  usersFor.value = null
  supportFor.value = null
  deletingId.value = null
}

/** The agency whose users (and user limit) are open below the table. */
const usersFor = ref<string | null>(null)
const usersAgency = computed(() => agencies.value.find((a) => a.id === usersFor.value) ?? null)

function openUsers(agency: AdminAgency) {
  usersFor.value = usersFor.value === agency.id ? null : agency.id
  fixFor.value = null
  waFor.value = null
  supportFor.value = null
  deletingId.value = null
}

/** Keeps the table's user count in step with the panel. */
function usersChanged(count: number, maxUsers: number | null) {
  const agency = usersAgency.value
  if (!agency) return
  agency.members = count
  agency.maxUsers = maxUsers
}

function userCount(agency: AdminAgency) {
  const n = formatNumber(agency.members, locale.value)
  return agency.maxUsers ? `${n} / ${formatNumber(agency.maxUsers, locale.value)}` : n
}

function openSupport(agency: AdminAgency) {
  supportFor.value = agency.id
  supportReason.value = ''
  supportError.value = null
}

async function submitSupport(agency: AdminAgency) {
  supportBusy.value = true
  supportError.value = null
  try {
    auth.addImpersonation(await startImpersonation(agency.id, supportReason.value.trim()))
    supportFor.value = null
  } catch (error) {
    supportError.value = fieldErrorKeys(error).reason ?? errorMessageKey(error)
  } finally {
    supportBusy.value = false
  }
}

/** Deleting an agency removes everything it owns, so the admin types its name first. */
const deletingId = ref<string | null>(null)
const deleteName = ref('')
const deleteBusy = ref(false)
const deletedNotice = ref<string | null>(null)
const deletingAgency = computed(() => agencies.value.find((a) => a.id === deletingId.value) ?? null)

function openDelete(agency: AdminAgency) {
  supportFor.value = null
  deletingId.value = agency.id
  deleteName.value = ''
  deletedNotice.value = null
}

async function confirmDelete(agency: AdminAgency) {
  deleteBusy.value = true
  errorKey.value = null
  try {
    await deleteAgency(agency.id, deleteName.value.trim())
    deletingId.value = null
    deletedNotice.value = agency.name
    await load()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    deleteBusy.value = false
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
  createdNotice.value = null
  try {
    const limit = String(form.maxUsers).trim()
    const created = await createAgency({
      name: form.name,
      slug: form.slug,
      products: form.products,
      maxUsers: limit === '' ? null : Number(limit),
    })
    Object.assign(form, { name: '', slug: '', maxUsers: '', products: ['fix'] })
    createdNotice.value = { name: created.name, code: created.signUpCode ?? null }
    creating.value = false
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
    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-if="auth.impersonation" class="banner banner-ok" data-test="support-started">
      {{
        t('admin.impersonation.started', {
          agency: auth.impersonation.agencyName,
          until: formatDateTime(auth.impersonation.expiresAt, locale),
        })
      }}
    </p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState v-else-if="agencies.length === 0" icon="users" :text="t('admin.agencies.empty')" />
    <div v-else class="table-wrap card">
      <table class="table stack-on-phone" data-test="agencies">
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
              <span class="agency-name">
                <strong>{{ agency.name }}</strong>
                <span class="muted small ltr">{{ agency.slug }}</span>
                <span v-if="agency.status === 'suspended'" class="badge badge-bad">{{
                  t('admin.agencies.suspended')
                }}</span>
              </span>
            </td>
            <td
              class="num"
              :data-label="t('admin.agencies.members')"
              :data-test="`users-count-${agency.id}`"
            >
              <bdi dir="ltr">{{ userCount(agency) }}</bdi>
            </td>
            <td class="num" :data-label="t('admin.agencies.listings')">
              {{ formatNumber(agency.activeListings, locale) }}
            </td>
            <td class="num" :data-label="t('admin.agencies.findings')">
              {{ formatNumber(agency.openFindings, locale) }}
            </td>
            <td v-for="product in PRODUCTS" :key="product" :data-label="t(`products.${product}`)">
              <input
                type="checkbox"
                role="switch"
                class="switch"
                :checked="agency.products.includes(product)"
                :aria-label="`${agency.name}: ${t(`products.${product}`)}`"
                @change="toggle(agency, product, ($event.target as HTMLInputElement).checked)"
              />
            </td>
            <td class="row-actions">
              <div class="actions">
                <button
                  type="button"
                  class="btn btn-small"
                  :aria-expanded="usersFor === agency.id"
                  :data-test="`users-${agency.id}`"
                  @click="openUsers(agency)"
                >
                  <AppIcon name="users" small />{{ t('admin.agencies.members') }}
                </button>
                <button
                  v-if="agency.products.includes('fix')"
                  type="button"
                  class="btn btn-small"
                  :aria-expanded="fixFor === agency.id"
                  :data-test="`fix-${agency.id}`"
                  @click="openFix(agency)"
                >
                  <AppIcon name="check" small />{{ t('fix.engagement.open') }}
                </button>
                <button
                  v-if="agency.products.includes('assistant')"
                  type="button"
                  class="btn btn-small"
                  :aria-expanded="waFor === agency.id"
                  :data-test="`wa-${agency.id}`"
                  @click="openWhatsApp(agency)"
                >
                  <AppIcon name="phone" small />{{ t('admin.agencies.whatsapp') }}
                </button>
                <button
                  v-if="agency.status === 'active'"
                  type="button"
                  class="btn btn-small"
                  :aria-expanded="supportFor === agency.id"
                  :data-test="`support-${agency.id}`"
                  @click="openSupport(agency)"
                >
                  <AppIcon name="eye" small />{{ t('admin.impersonation.open') }}
                </button>
                <button
                  type="button"
                  class="btn btn-small btn-danger"
                  :aria-expanded="deletingId === agency.id"
                  :data-test="`delete-agency-${agency.id}`"
                  @click="openDelete(agency)"
                >
                  {{ t('admin.agencies.delete') }}
                </button>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <AgencyUsersPanel
      v-if="usersAgency"
      :agency-id="usersAgency.id"
      :agency-name="usersAgency.name"
      :code="usersAgency.signUpCode ?? null"
      @code="(code) => usersAgency && (usersAgency.signUpCode = code)"
      @changed="usersChanged"
      @close="usersFor = null"
    />

    <FixEngagementPanel
      v-if="fixAgency"
      :agency-id="fixAgency.id"
      :agency-name="fixAgency.name"
      @close="fixFor = null"
    />

    <WhatsAppPanel
      v-if="waAgency"
      :agency-id="waAgency.id"
      :agency-name="waAgency.name"
      @close="waFor = null"
    />

    <form
      v-if="supportAgency"
      class="card stack support-form"
      novalidate
      data-test="support-form"
      @submit.prevent="submitSupport(supportAgency)"
    >
      <h2>{{ t('admin.impersonation.title', { agency: supportAgency.name }) }}</h2>
      <div class="field">
        <label for="support-reason">{{ t('admin.impersonation.reason') }}</label>
        <textarea
          id="support-reason"
          v-model="supportReason"
          class="input"
          rows="2"
          maxlength="500"
          :aria-invalid="!!supportError"
        ></textarea>
        <p class="hint">{{ t('admin.impersonation.reasonHint') }}</p>
        <p v-if="supportError" class="error-text" role="alert">{{ t(supportError) }}</p>
      </div>
      <p class="muted small">{{ t('admin.impersonation.terms') }}</p>
      <div class="row wrap">
        <button class="btn btn-primary" type="submit" :disabled="supportBusy">
          {{ t('admin.impersonation.startButton') }}
        </button>
        <button type="button" class="btn" @click="supportFor = null">
          {{ t('admin.impersonation.cancel') }}
        </button>
      </div>
    </form>

    <form
      v-if="deletingAgency"
      class="card stack"
      role="alertdialog"
      novalidate
      data-test="delete-agency"
      @submit.prevent="confirmDelete(deletingAgency)"
    >
      <h2>{{ t('admin.agencies.deleteTitle', { name: deletingAgency.name }) }}</h2>
      <p>{{ t('admin.agencies.deleteWarning') }}</p>
      <div class="field">
        <label for="delete-agency-name">{{
          t('admin.agencies.deleteConfirm', { name: deletingAgency.name })
        }}</label>
        <input
          id="delete-agency-name"
          v-model="deleteName"
          class="input"
          autocomplete="off"
          data-test="delete-agency-name"
        />
      </div>
      <div class="row wrap">
        <button
          class="btn btn-danger"
          type="submit"
          :disabled="deleteBusy || deleteName.trim() !== deletingAgency.name"
          data-test="confirm-delete-agency"
        >
          {{ t('admin.agencies.deleteButton') }}
        </button>
        <button type="button" class="btn" @click="deletingId = null">
          {{ t('admin.cancel') }}
        </button>
      </div>
    </form>
    <p v-if="deletedNotice" class="banner banner-ok" data-test="agency-deleted">
      {{ t('admin.agencies.deleted', { name: deletedNotice }) }}
    </p>

    <p v-if="createdNotice" class="banner banner-ok" data-test="agency-created">
      {{ t('admin.agencies.created', { name: createdNotice.name }) }}
      <bdi v-if="createdNotice.code" dir="ltr" class="code">{{ createdNotice.code }}</bdi>
    </p>
    <div v-if="!creating">
      <button
        type="button"
        class="btn btn-primary"
        data-test="open-create-agency"
        @click="openCreate"
      >
        <AppIcon name="plus" small />{{ t('admin.agencies.add') }}
      </button>
    </div>
    <form v-else class="card stack" novalidate data-test="create-agency" @submit.prevent="submit">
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
          <label for="agency-max-users">{{ t('admin.users.limit') }}</label>
          <input
            id="agency-max-users"
            v-model="form.maxUsers"
            class="input"
            type="number"
            min="1"
            inputmode="numeric"
            dir="ltr"
            :aria-invalid="!!formErrors.maxUsers"
            data-test="agency-max-users"
          />
          <p class="hint">{{ t('admin.users.limitHint') }}</p>
          <p v-if="formErrors.maxUsers" class="error-text">{{ t(formErrors.maxUsers) }}</p>
        </div>
      </div>
      <fieldset class="products">
        <legend>{{ t('admin.agencies.products') }}</legend>
        <label v-for="product in PRODUCTS" :key="product">
          <input v-model="form.products" type="checkbox" :value="product" />
          {{ t(`products.${product}`) }}
        </label>
      </fieldset>
      <div class="row">
        <button class="btn btn-primary" type="submit" :disabled="saving">
          {{ t('admin.agencies.createButton') }}
        </button>
        <button
          type="button"
          class="btn"
          data-test="cancel-create-agency"
          @click="creating = false"
        >
          {{ t('admin.cancel') }}
        </button>
      </div>
    </form>
  </div>
</template>

<style scoped>
.code {
  font-weight: 600;
  letter-spacing: 0.06em;
  margin-inline-start: 6px;
}

.agency-name {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
}

.support-form {
  border-color: var(--amber);
}

.support-form textarea {
  min-height: 5rem;
}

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
</style>
