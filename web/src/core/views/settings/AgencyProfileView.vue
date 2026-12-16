<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getAgencyProfile, updateAgencyProfile, type AgencyProfile } from '@/api/agency'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'
import AppIcon from '@/core/components/AppIcon.vue'

const { t } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()

// Voice and templates join with Studio (architecture §4.3a); price rules with Fix.
const tabs = ['details', 'agents'] as const
type Tab = (typeof tabs)[number]
const fieldsByTab: Record<Tab, string[]> = {
  details: [
    'displayNameEn',
    'displayNameAr',
    'primaryColor',
    'whatsAppNumber',
    'website',
    'addressLine',
    'outdatedAfterMonths',
  ],
  agents: ['agents', 'alertPhone'],
}
const DEFAULT_OUTDATED_MONTHS = 6

const active = ref<Tab>('details')
const loading = ref(true)
const saving = ref(false)
const saved = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})

const form = reactive({
  displayNameEn: '',
  displayNameAr: '',
  primaryColor: '',
  whatsAppNumber: '',
  website: '',
  addressLine: '',
  outdatedCheck: true,
  outdatedMonths: DEFAULT_OUTDATED_MONTHS,
  alertPhone: '',
  alertPhoneOptedOut: false,
})
const agents = ref<{ code: string; name: string; phone: string; optedOut: boolean }[]>([])

const readOnly = computed(() => !auth.canReview)
const tabHasError = (tab: Tab) => fieldsByTab[tab].some((f) => fieldErrors.value[f])
const colorValid = computed(() => /^#[0-9a-fA-F]{6}$/.test(form.primaryColor))

function fill(profile: AgencyProfile) {
  form.displayNameEn = profile.displayNameEn ?? ''
  form.displayNameAr = profile.displayNameAr ?? ''
  form.primaryColor = profile.primaryColor ?? ''
  form.whatsAppNumber = profile.whatsAppNumber ?? ''
  form.website = profile.website ?? ''
  form.addressLine = profile.addressLine ?? ''
  const months = profile.outdatedAfterMonths ?? DEFAULT_OUTDATED_MONTHS
  form.outdatedCheck = months > 0
  form.outdatedMonths = months > 0 ? months : DEFAULT_OUTDATED_MONTHS
  agents.value = (profile.agents ?? []).map((a) => ({ code: a.code, name: a.name ?? '', phone: a.phone, optedOut: !!a.optedOut }))
  form.alertPhone = profile.alertPhone ?? ''
  form.alertPhoneOptedOut = !!profile.alertPhoneOptedOut
}

const orNull = (value: string) => value.trim() || null

onMounted(async () => {
  try {
    fill(await getAgencyProfile())
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
})

async function save() {
  saving.value = true
  saved.value = false
  errorKey.value = null
  fieldErrors.value = {}
  try {
    fill(
      await updateAgencyProfile({
        displayNameEn: orNull(form.displayNameEn),
        displayNameAr: orNull(form.displayNameAr),
        primaryColor: orNull(form.primaryColor),
        whatsAppNumber: orNull(form.whatsAppNumber),
        website: orNull(form.website),
        addressLine: orNull(form.addressLine),
        outdatedAfterMonths: form.outdatedCheck ? Number(form.outdatedMonths) : 0,
        agents: agents.value
          .filter((a) => a.code.trim() || a.phone.trim())
          .map((a) => ({ code: a.code.trim(), name: a.name.trim() || null, phone: a.phone.trim() })),
        alertPhone: orNull(form.alertPhone),
      }),
    )
    saved.value = true
    // The menu shows the agency's name from its profile: pick up a new one.
    void agencyStore.load(auth.currentAgency?.id ?? null)
  } catch (error) {
    fieldErrors.value = fieldErrorKeys(error)
    const firstTab = tabs.find(tabHasError)
    if (firstTab) active.value = firstTab
    else errorKey.value = errorMessageKey(error)
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <section class="stack">
    <p v-if="auth.currentAgency?.readOnly" class="banner" data-test="read-only">
      <AppIcon name="eye" />{{ t('errors.impersonation_read_only') }}
    </p>

    <nav class="tabs" role="tablist">
      <button
        v-for="tab in tabs"
        :key="tab"
        type="button"
        role="tab"
        class="tab"
        :aria-selected="active === tab"
        :data-test="`tab-${tab}`"
        @click="active = tab"
      >
        {{ t(`settings.profile.tabs.${tab}`) }}
        <span
          v-if="tabHasError(tab)"
          class="tab-error"
          :aria-label="t('settings.profile.hasErrors')"
          >!</span
        >
      </button>
    </nav>

    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <form v-else class="stack" novalidate data-test="profile-form" @submit.prevent="save">
      <fieldset class="card stack" :disabled="readOnly">
        <template v-if="active === 'details'">
          <div class="form-grid details-row">
            <div class="field">
              <label for="name-en">{{ t('settings.profile.nameEn') }}</label>
              <input
                id="name-en"
                v-model="form.displayNameEn"
                class="input"
                dir="ltr"
                maxlength="120"
                :aria-invalid="!!fieldErrors.displayNameEn"
              />
              <p v-if="fieldErrors.displayNameEn" class="error-text">
                {{ t(fieldErrors.displayNameEn) }}
              </p>
            </div>
            <div class="field">
              <label for="name-ar">{{ t('settings.profile.nameAr') }}</label>
              <input
                id="name-ar"
                v-model="form.displayNameAr"
                class="input"
                dir="rtl"
                lang="ar"
                maxlength="120"
                :aria-invalid="!!fieldErrors.displayNameAr"
              />
              <p v-if="fieldErrors.displayNameAr" class="error-text">
                {{ t(fieldErrors.displayNameAr) }}
              </p>
            </div>
            <div class="field color-field">
              <label for="color">{{ t('settings.profile.color') }}</label>
              <input
                id="color"
                :value="colorValid ? form.primaryColor : '#0c4a6e'"
                type="color"
                class="swatch"
                :aria-label="t('settings.profile.colorPicker')"
                :aria-invalid="!!fieldErrors.primaryColor"
                data-test="color"
                @input="form.primaryColor = ($event.target as HTMLInputElement).value"
              />
              <p v-if="fieldErrors.primaryColor" class="error-text">
                {{ t(fieldErrors.primaryColor) }}
              </p>
            </div>
          </div>
          <div class="form-grid">
            <div class="field">
              <label for="whatsapp">{{ t('settings.profile.whatsApp') }}</label>
              <input
                id="whatsapp"
                v-model="form.whatsAppNumber"
                class="input"
                type="tel"
                dir="ltr"
                :aria-invalid="!!fieldErrors.whatsAppNumber"
                data-test="whatsapp"
              />
              <p v-if="fieldErrors.whatsAppNumber" class="error-text" data-test="whatsapp-error">
                {{ t(fieldErrors.whatsAppNumber) }}
              </p>
            </div>
            <div class="field">
              <label for="website">{{ t('settings.profile.website') }}</label>
              <input
                id="website"
                v-model="form.website"
                class="input"
                type="url"
                dir="ltr"
                placeholder="https://"
                :aria-invalid="!!fieldErrors.website"
              />
              <p v-if="fieldErrors.website" class="error-text">{{ t(fieldErrors.website) }}</p>
            </div>
          </div>
          <div class="field">
            <label for="address">{{ t('settings.profile.address') }}</label>
            <input
              id="address"
              v-model="form.addressLine"
              class="input"
              dir="auto"
              maxlength="200"
              :aria-invalid="!!fieldErrors.addressLine"
            />
            <p v-if="fieldErrors.addressLine" class="error-text">
              {{ t(fieldErrors.addressLine) }}
            </p>
          </div>
          <div class="field">
            <div class="row outdated-line">
              <label class="check">
                <input v-model="form.outdatedCheck" type="checkbox" data-test="outdated-check" />
                {{ t('settings.profile.outdatedCheck') }}
              </label>
              <template v-if="form.outdatedCheck">
                <input
                  id="outdated-months"
                  v-model.number="form.outdatedMonths"
                  class="input months num"
                  type="number"
                  min="1"
                  max="60"
                  inputmode="numeric"
                  :aria-label="t('settings.profile.months')"
                  :aria-invalid="!!fieldErrors.outdatedAfterMonths"
                  data-test="outdated-months"
                />
                <span>{{ t('settings.profile.months') }}</span>
              </template>
              <span
                class="info"
                role="img"
                tabindex="0"
                :title="t('settings.profile.outdatedHint')"
                :aria-label="t('settings.profile.outdatedHint')"
                data-test="outdated-info"
              >
                <AppIcon name="info" small />
              </span>
            </div>
            <p v-if="fieldErrors.outdatedAfterMonths" class="error-text" data-test="outdated-error">
              {{ t(fieldErrors.outdatedAfterMonths) }}
            </p>
          </div>
        </template>

        <template v-else>
          <p class="hint">{{ t('settings.profile.agents.hint') }}</p>
          <div v-for="(a, i) in agents" :key="i" class="row" data-test="agent-row">
            <input v-model="a.code" class="input" dir="ltr" maxlength="20" :aria-label="t('settings.profile.agents.code')" :placeholder="t('settings.profile.agents.code')" />
            <input v-model="a.name" class="input" dir="auto" maxlength="40" :aria-label="t('settings.profile.agents.name')" :placeholder="t('settings.profile.agents.name')" />
            <input v-model="a.phone" class="input" type="tel" dir="ltr" :aria-label="t('settings.profile.agents.phone')" :placeholder="t('settings.profile.agents.phone')" />
            <span v-if="a.optedOut" class="hint">{{ t('settings.profile.agents.optedOut') }}</span>
            <button type="button" class="btn btn-ghost btn-small" @click="agents.splice(i, 1)">{{ t('settings.profile.agents.remove') }}</button>
          </div>
          <div>
            <button type="button" class="btn btn-small" data-test="add-agent" @click="agents.push({ code: '', name: '', phone: '', optedOut: false })">
              <AppIcon name="plus" small />{{ t('settings.profile.agents.add') }}
            </button>
          </div>
          <p v-if="fieldErrors.agents" class="error-text">{{ t(fieldErrors.agents) }}</p>
          <div class="field">
            <label for="alert-phone">{{ t('settings.profile.agents.officePhone') }}</label>
            <input id="alert-phone" v-model="form.alertPhone" class="input" type="tel" dir="ltr" :aria-invalid="!!fieldErrors.alertPhone" />
            <span v-if="form.alertPhoneOptedOut" class="hint">{{ t('settings.profile.agents.optedOut') }}</span>
            <p v-if="fieldErrors.alertPhone" class="error-text">{{ t(fieldErrors.alertPhone) }}</p>
          </div>
        </template>
      </fieldset>

      <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
      <p v-if="saved" class="banner banner-ok" role="status" data-test="saved">
        <AppIcon name="check" />{{ t('settings.profile.saved') }}
      </p>
      <div v-if="!readOnly" class="row save">
        <button class="btn btn-primary" type="submit" :disabled="saving" data-test="save">
          {{ t('settings.profile.save') }}
        </button>
      </div>
    </form>
  </section>
</template>

<style scoped>
.ok-text {
  color: var(--ok);
  font-weight: 600;
}

bdi.code {
  font-family: ui-monospace, monospace;
}

fieldset {
  margin: 0;
  min-inline-size: 0;
}

.tab-error {
  display: inline-grid;
  place-items: center;
  inline-size: 18px;
  block-size: 18px;
  margin-inline-start: 4px;
  border-radius: 50%;
  background: var(--coral);
  color: #fff;
  font-size: 12px;
  font-weight: 700;
}

.swatch {
  flex: none;
  inline-size: 44px;
  block-size: 44px;
  padding: 2px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--card);
}

.details-row {
  grid-template-columns: 1fr 1fr auto;
}

@media (max-width: 600px) {
  .details-row {
    grid-template-columns: 1fr;
  }
}

.outdated-line {
  flex-wrap: wrap;
  align-items: center;
}

.info {
  display: inline-grid;
  color: var(--muted, inherit);
  cursor: help;
}

.check {
  display: flex;
  gap: 8px;
  align-items: center;
  font-weight: 600;
}

.months {
  max-inline-size: 6rem;
}

.input.code {
  font-family: ui-monospace, Menlo, Consolas, monospace;
  font-size: 15px;
}

.save {
  justify-content: flex-end;
}
</style>
