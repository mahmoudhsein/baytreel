<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getAgencyProfile, updateAgencyProfile, type AgencyProfile } from '@/api/agency'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import SocialAccountsCard from './SocialAccountsCard.vue'

const { t } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()

// Voice and templates join with Studio (architecture §4.3a); price rules with Fix.
const tabs = ['profile', 'recipients', 'social'] as const
type Tab = (typeof tabs)[number]
const fieldsByTab: Record<Tab, string[]> = {
  profile: [
    'displayNameEn',
    'displayNameAr',
    'primaryColor',
    'whatsAppNumber',
    'website',
    'addressLine',
    'outdatedAfterMonths',
  ],
  recipients: ['agents'],
  social: [],
}
const DEFAULT_OUTDATED_MONTHS = 6
/** Shown (and offered by the picker) while no brand colour is set. */
const DEFAULT_COLOUR = '#0c4a6e'
/** Country codes offered next to the WhatsApp number; Lebanon first. */
const COUNTRY_CODES = [
  '+961',
  '+971',
  '+966',
  '+974',
  '+965',
  '+962',
  '+20',
  '+90',
  '+357',
  '+44',
  '+1',
]
const DEFAULT_CODE = COUNTRY_CODES[0]!

/** Splits a stored E.164 number into the country code the page offers and the rest. */
function splitPhone(e164: string | null | undefined) {
  const number = (e164 ?? '').trim()
  const code = [...COUNTRY_CODES]
    .sort((a, b) => b.length - a.length)
    .find((c) => number.startsWith(c))
  return code ? { code, local: number.slice(code.length) } : { code: DEFAULT_CODE, local: number }
}

/** What is sent: a number typed with its own + stays as typed, otherwise the chosen code and the number without its leading 0. */
function joinPhone(code: string, local: string) {
  const text = local.trim()
  if (!text) return null
  return text.startsWith('+') ? text : `${code}${text.replace(/^0+/, '')}`
}

/** `/settings/social` opens the Social accounts tab: Zernio's connect pages return there, and Share sends people there. */
const active = ref<Tab>(window.location.pathname.endsWith('/settings/social') ? 'social' : 'profile')
const loading = ref(true)
const saving = ref(false)
const saved = ref(false)
/** The "saved" snackbar stays up for a moment, then goes. */
const SNACKBAR_MS = 2500
let snackbarTimer: ReturnType<typeof setTimeout> | undefined
function showSaved() {
  saved.value = true
  clearTimeout(snackbarTimer)
  snackbarTimer = setTimeout(() => (saved.value = false), SNACKBAR_MS)
}
onBeforeUnmount(() => clearTimeout(snackbarTimer))
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})

const form = reactive({
  displayNameEn: '',
  displayNameAr: '',
  primaryColor: '',
  whatsAppCode: DEFAULT_CODE,
  whatsAppLocal: '',
  website: '',
  addressLine: '',
  outdatedCheck: true,
  outdatedMonths: DEFAULT_OUTDATED_MONTHS,
})
const agents = ref<{ code: string; name: string; phone: string; optedOut: boolean }[]>([])

const readOnly = computed(() => !auth.canReview)
const tabHasError = (tab: Tab) => fieldsByTab[tab].some((f) => fieldErrors.value[f])
const colorValid = computed(() => /^#[0-9a-fA-F]{6}$/.test(form.primaryColor))

function fill(profile: AgencyProfile) {
  form.displayNameEn = profile.displayNameEn ?? ''
  form.displayNameAr = profile.displayNameAr ?? ''
  form.primaryColor = profile.primaryColor ?? ''
  const wa = splitPhone(profile.whatsAppNumber)
  form.whatsAppCode = wa.code
  form.whatsAppLocal = wa.local
  form.website = profile.website ?? ''
  form.addressLine = profile.addressLine ?? ''
  const months = profile.outdatedAfterMonths ?? DEFAULT_OUTDATED_MONTHS
  form.outdatedCheck = months > 0
  form.outdatedMonths = months > 0 ? months : DEFAULT_OUTDATED_MONTHS
  agents.value = (profile.agents ?? []).map((a) => ({
    code: a.code,
    name: a.name ?? '',
    phone: a.phone,
    optedOut: !!a.optedOut,
  }))
  // With no consultants yet, start with an empty row so the first one can be typed straight in.
  if (!agents.value.length) agents.value.push({ code: '', name: '', phone: '', optedOut: false })
  loaded.value = profile
  baseline.value = snapshot()
}

const orNull = (value: string) => value.trim() || null

/** What the page held when it was last loaded or saved, to tell unsaved changes and to cancel them. */
const loaded = ref<AgencyProfile | null>(null)
const baseline = ref('')
const snapshot = () => JSON.stringify([form, agents.value])
const dirty = computed(() => !loading.value && snapshot() !== baseline.value)
function cancel() {
  if (loaded.value) fill(loaded.value)
  fieldErrors.value = {}
  errorKey.value = null
  saved.value = false
}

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
        whatsAppNumber: joinPhone(form.whatsAppCode, form.whatsAppLocal),
        website: orNull(form.website),
        addressLine: orNull(form.addressLine),
        outdatedAfterMonths: form.outdatedCheck ? Number(form.outdatedMonths) : 0,
        agents: agents.value
          .filter((a) => a.code.trim() || a.phone.trim())
          .map((a) => ({
            code: a.code.trim(),
            name: a.name.trim() || null,
            phone: a.phone.trim(),
          })),
      }),
    )
    showSaved()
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

    <SocialAccountsCard v-if="active === 'social'" />
    <p v-else-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <form v-else class="stack" novalidate data-test="profile-form" @submit.prevent="save">
      <fieldset class="stack" :disabled="readOnly">
        <template v-if="active === 'profile'">
          <section class="group stack" data-test="group-identity">
            <h3>{{ t('settings.profile.identity') }}</h3>
            <div class="identity-grid">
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
              <div class="field colour-field">
                <label for="color">{{ t('settings.profile.color') }}</label>
                <div class="row">
                  <input
                    :value="colorValid ? form.primaryColor : DEFAULT_COLOUR"
                    type="color"
                    class="swatch"
                    :aria-label="t('settings.profile.colorPicker')"
                    @input="form.primaryColor = ($event.target as HTMLInputElement).value"
                  />
                  <input
                    id="color"
                    :value="form.primaryColor || DEFAULT_COLOUR"
                    class="input hex"
                    dir="ltr"
                    maxlength="7"
                    :aria-invalid="!!fieldErrors.primaryColor"
                    data-test="color"
                    @input="form.primaryColor = ($event.target as HTMLInputElement).value"
                  />
                </div>
                <p v-if="fieldErrors.primaryColor" class="error-text">
                  {{ t(fieldErrors.primaryColor) }}
                </p>
              </div>
            </div>
          </section>

          <section class="group stack" data-test="group-contact">
            <h3>{{ t('settings.profile.contact') }}</h3>
            <div class="form-grid">
              <div class="field">
                <label for="whatsapp">{{ t('settings.profile.whatsApp') }}</label>
                <div class="row phone-row" dir="ltr">
                  <select
                    v-model="form.whatsAppCode"
                    class="input code-select"
                    :aria-label="t('settings.profile.countryCode')"
                    data-test="whatsapp-code"
                  >
                    <option v-for="c in COUNTRY_CODES" :key="c" :value="c">{{ c }}</option>
                  </select>
                  <input
                    id="whatsapp"
                    v-model="form.whatsAppLocal"
                    class="input"
                    type="tel"
                    :aria-invalid="!!fieldErrors.whatsAppNumber"
                    data-test="whatsapp"
                  />
                </div>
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
          </section>

          <section class="group stack" data-test="group-freshness">
            <div class="row between">
              <div>
                <h3>
                  {{ t('settings.profile.freshness') }}
                  <InfoTip :text="t('settings.profile.freshnessHint')" />
                </h3>
              </div>
              <input
                v-model="form.outdatedCheck"
                type="checkbox"
                class="switch"
                role="switch"
                :aria-label="t('settings.profile.freshness')"
                data-test="outdated-check"
              />
            </div>
            <div v-if="form.outdatedCheck" class="row">
              <label for="outdated-months">{{ t('settings.profile.flagAfter') }}</label>
              <input
                id="outdated-months"
                v-model.number="form.outdatedMonths"
                class="input months num"
                type="number"
                min="1"
                max="60"
                inputmode="numeric"
                :aria-invalid="!!fieldErrors.outdatedAfterMonths"
                data-test="outdated-months"
              />
              <span>{{ t('settings.profile.months') }}</span>
            </div>
            <p v-if="fieldErrors.outdatedAfterMonths" class="error-text" data-test="outdated-error">
              {{ t(fieldErrors.outdatedAfterMonths) }}
            </p>
          </section>
        </template>

        <template v-else>
          <div>
            <button
              type="button"
              class="btn btn-primary"
              data-test="add-agent"
              @click="agents.push({ code: '', name: '', phone: '', optedOut: false })"
            >
              <AppIcon name="plus" small />{{ t('settings.profile.agents.add') }}
            </button>
          </div>
          <div v-for="(a, i) in agents" :key="i" class="row" data-test="agent-row">
            <input
              v-model="a.code"
              class="input"
              dir="ltr"
              maxlength="20"
              :aria-label="t('settings.profile.agents.code')"
              :placeholder="t('settings.profile.agents.codePlaceholder')"
            />
            <input
              v-model="a.name"
              class="input"
              dir="auto"
              maxlength="40"
              :aria-label="t('settings.profile.agents.name')"
              :placeholder="t('settings.profile.agents.namePlaceholder')"
            />
            <input
              v-model="a.phone"
              class="input"
              type="tel"
              dir="ltr"
              :aria-label="t('settings.profile.agents.phone')"
              :placeholder="t('settings.profile.agents.phonePlaceholder')"
            />
            <span v-if="a.optedOut" class="status-note">{{
              t('settings.profile.agents.optedOut')
            }}</span>
            <button
              v-if="a.code || a.name || a.phone"
              type="button"
              class="btn btn-danger"
              @click="agents.splice(i, 1)"
            >
              {{ t('settings.profile.agents.remove') }}
            </button>
          </div>
          <p v-if="fieldErrors.agents" class="error-text">{{ t(fieldErrors.agents) }}</p>
        </template>
      </fieldset>

      <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
      <div v-if="!readOnly" class="action-bar" data-test="action-bar">
        <span class="muted small" :class="{ pending: dirty }" data-test="unsaved">
          {{ dirty ? t('settings.profile.unsaved') : '' }}
        </span>
        <button
          type="button"
          class="btn"
          :disabled="!dirty || saving"
          data-test="cancel"
          @click="cancel"
        >
          {{ t('settings.profile.cancel') }}
        </button>
        <button class="btn btn-primary" type="submit" :disabled="!dirty || saving" data-test="save">
          {{ t('settings.profile.save') }}
        </button>
      </div>
    </form>

    <Transition name="snack">
      <p v-if="saved" class="snackbar" role="status" data-test="saved">
        <AppIcon name="check" />{{ t('settings.profile.saved') }}
      </p>
    </Transition>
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

.identity-grid {
  display: grid;
  gap: 14px;
  grid-template-columns: minmax(0, 2fr) minmax(0, 2fr) minmax(0, 1fr);
  align-items: start;
}

@media (max-width: 700px) {
  .identity-grid {
    grid-template-columns: 1fr;
  }
}

.group {
  padding: 16px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--card);
}

.group h3 {
  margin: 0;
  font-size: 16px;
}

.between {
  justify-content: space-between;
  align-items: flex-start;
}

.phone-row .code-select {
  flex: none;
  inline-size: 6.5rem;
}

.colour-field .row {
  flex-wrap: nowrap;
}

.hex {
  flex: 1;
  min-inline-size: 0;
  color: var(--ink);
}

fieldset {
  margin: 0;
  padding: 0;
  border: 0;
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

.snackbar {
  position: fixed;
  inset-inline: 0;
  inset-block-end: calc(96px + env(safe-area-inset-bottom, 0px));
  z-index: 20;
  display: flex;
  gap: 8px;
  align-items: center;
  inline-size: fit-content;
  max-inline-size: calc(100% - 32px);
  margin-inline: auto;
  padding: 10px 16px;
  border-radius: var(--radius-pill);
  background: var(--ink);
  color: var(--card);
  font-weight: 600;
  box-shadow: 0 8px 24px #0f1b2d33;
}

.snack-enter-active,
.snack-leave-active {
  transition:
    opacity 0.2s,
    transform 0.2s;
}

.snack-enter-from,
.snack-leave-to {
  opacity: 0;
  transform: translateY(8px);
}

.action-bar {
  position: sticky;
  inset-block-end: 0;
  z-index: 4;
  display: flex;
  gap: 8px;
  align-items: center;
  justify-content: flex-end;
  padding: 12px 0;
  background: var(--bg);
}

/* Below the desktop layout the app's bottom tabs are fixed to the screen edge: sit above them. */
@media (max-width: 819px) {
  .action-bar {
    inset-block-end: calc(76px + env(safe-area-inset-bottom, 0px));
  }
}

.action-bar .muted {
  margin-inline-end: auto;
}

.action-bar .pending {
  color: var(--amber, inherit);
  font-weight: 600;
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
