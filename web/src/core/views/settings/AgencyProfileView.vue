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
const tabs = ['brand', 'contacts', 'agents', 'rules'] as const
type Tab = (typeof tabs)[number]
const fieldsByTab: Record<Tab, string[]> = {
  brand: ['displayNameEn', 'displayNameAr', 'primaryColor'],
  contacts: ['officePhones', 'whatsAppNumber', 'website', 'addressLine'],
  agents: ['agents', 'alertPhone'],
  rules: ['refPattern', 'outdatedAfterMonths'],
}
const MAX_PHONES = 5
const DEFAULT_OUTDATED_MONTHS = 6

const active = ref<Tab>('brand')
const loading = ref(true)
const saving = ref(false)
const saved = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})

const form = reactive({
  displayNameEn: '',
  displayNameAr: '',
  primaryColor: '',
  officePhones: [''] as string[],
  whatsAppNumber: '',
  website: '',
  addressLine: '',
  refPattern: '',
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
  form.officePhones = profile.officePhones?.length ? [...profile.officePhones] : ['']
  form.whatsAppNumber = profile.whatsAppNumber ?? ''
  form.website = profile.website ?? ''
  form.addressLine = profile.addressLine ?? ''
  form.refPattern = profile.refPattern ?? ''
  const months = profile.outdatedAfterMonths ?? DEFAULT_OUTDATED_MONTHS
  form.outdatedCheck = months > 0
  form.outdatedMonths = months > 0 ? months : DEFAULT_OUTDATED_MONTHS
  agents.value = (profile.agents ?? []).map((a) => ({ code: a.code, name: a.name ?? '', phone: a.phone, optedOut: !!a.optedOut }))
  form.alertPhone = profile.alertPhone ?? ''
  form.alertPhoneOptedOut = !!profile.alertPhoneOptedOut
}

const orNull = (value: string) => value.trim() || null

/**
 * A REF to try the pattern on, so nobody has to read regular expressions to know it works. The
 * browser's patterns read named groups the same way as the server's, (?<agent>…).
 */
const refSample = ref('')
const refTest = computed(() => {
  const sample = refSample.value.trim()
  const pattern = form.refPattern.trim()
  if (!sample || !pattern) return null
  let regex: RegExp
  try {
    regex = new RegExp(pattern)
  } catch {
    return { kind: 'invalid' as const }
  }
  const match = regex.exec(sample)
  if (!match) return { kind: 'no' as const }
  return { kind: 'yes' as const, agent: match.groups?.agent ?? null }
})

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
        officePhones: form.officePhones.map((p) => p.trim()).filter(Boolean),
        whatsAppNumber: orNull(form.whatsAppNumber),
        website: orNull(form.website),
        addressLine: orNull(form.addressLine),
        refPattern: orNull(form.refPattern),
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
        <template v-if="active === 'brand'">
          <div class="form-grid">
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
          </div>
          <div class="field">
            <label for="color">{{ t('settings.profile.color') }}</label>
            <div class="row">
              <input
                :value="colorValid ? form.primaryColor : '#0c4a6e'"
                type="color"
                class="swatch"
                :aria-label="t('settings.profile.colorPicker')"
                @input="form.primaryColor = ($event.target as HTMLInputElement).value"
              />
              <input
                id="color"
                v-model="form.primaryColor"
                class="input hex"
                dir="ltr"
                maxlength="7"
                placeholder="#1d3b2f"
                :aria-invalid="!!fieldErrors.primaryColor"
                data-test="color"
              />
            </div>
            <p class="hint">{{ t('settings.profile.colorHint') }}</p>
            <p v-if="fieldErrors.primaryColor" class="error-text">
              {{ t(fieldErrors.primaryColor) }}
            </p>
          </div>
        </template>

        <template v-else-if="active === 'agents'">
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

        <template v-else-if="active === 'contacts'">
          <div class="field">
            <label for="phone-0">{{ t('settings.profile.officePhones') }}</label>
            <div v-for="(_, i) in form.officePhones" :key="i" class="row">
              <input
                :id="`phone-${i}`"
                v-model="form.officePhones[i]"
                class="input"
                type="tel"
                dir="ltr"
                :aria-label="i ? t('settings.profile.officePhoneN', { n: i + 1 }) : undefined"
                :aria-invalid="!!fieldErrors.officePhones"
                :data-test="`phone-${i}`"
              />
              <button
                v-if="form.officePhones.length > 1"
                type="button"
                class="btn btn-ghost btn-small"
                @click="form.officePhones.splice(i, 1)"
              >
                {{ t('settings.profile.remove') }}
              </button>
            </div>
            <div>
              <button
                v-if="form.officePhones.length < MAX_PHONES"
                type="button"
                class="btn btn-small"
                data-test="add-phone"
                @click="form.officePhones.push('')"
              >
                <AppIcon name="plus" small />{{ t('settings.profile.addPhone') }}
              </button>
            </div>
            <p v-if="fieldErrors.officePhones" class="error-text">
              {{ t(fieldErrors.officePhones) }}
            </p>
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
              <p class="hint">{{ t('settings.profile.whatsAppHint') }}</p>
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
            <p class="hint">{{ t('settings.profile.addressHint') }}</p>
            <p v-if="fieldErrors.addressLine" class="error-text">
              {{ t(fieldErrors.addressLine) }}
            </p>
          </div>
        </template>

        <template v-else>
          <div class="field">
            <label for="ref-pattern">{{ t('settings.profile.refPattern') }}</label>
            <input
              id="ref-pattern"
              v-model="form.refPattern"
              class="input code"
              dir="ltr"
              spellcheck="false"
              placeholder="^(?<agent>[A-Z]{2})\d{4,6}$"
              :aria-invalid="!!fieldErrors.refPattern"
            />
            <p class="hint">{{ t('settings.profile.refPatternHint') }}</p>
            <p class="hint">
              {{ t('settings.profile.refPatternExample') }}
              <bdi dir="ltr" class="code">^(?&lt;agent&gt;[A-Z]{2})\d{4,6}$</bdi>
            </p>
            <p v-if="fieldErrors.refPattern" class="error-text">
              {{ t('settings.profile.refPatternInvalid') }}
            </p>
            <div class="row wrap ref-try">
              <label for="ref-sample" class="small">{{ t('settings.profile.refTry') }}</label>
              <input
                id="ref-sample"
                v-model="refSample"
                class="input ref-sample"
                dir="ltr"
                spellcheck="false"
                placeholder="AB12345"
                data-test="ref-sample"
              />
              <span
                v-if="refTest"
                :class="['small', refTest.kind === 'yes' ? 'ok-text' : 'error-text']"
                data-test="ref-result"
                >{{
                  refTest.kind === 'yes'
                    ? refTest.agent
                      ? t('settings.profile.refMatchAgent', { agent: refTest.agent })
                      : t('settings.profile.refMatch')
                    : refTest.kind === 'no'
                      ? t('settings.profile.refNoMatch')
                      : t('settings.profile.refPatternInvalid')
                }}</span
              >
            </div>
          </div>
          <div class="field">
            <label class="check">
              <input v-model="form.outdatedCheck" type="checkbox" data-test="outdated-check" />
              {{ t('settings.profile.outdatedCheck') }}
            </label>
            <div v-if="form.outdatedCheck" class="row">
              <label for="outdated-months">{{ t('settings.profile.outdatedAfter') }}</label>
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
            <p class="hint">{{ t('settings.profile.outdatedHint') }}</p>
            <p v-if="fieldErrors.outdatedAfterMonths" class="error-text" data-test="outdated-error">
              {{ t(fieldErrors.outdatedAfterMonths) }}
            </p>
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
.ref-try {
  gap: 8px;
}

.ref-sample {
  inline-size: 12rem;
  font-family: ui-monospace, monospace;
}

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

.hex {
  max-inline-size: 10rem;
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
