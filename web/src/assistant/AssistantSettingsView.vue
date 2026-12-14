<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  checkWhatsApp,
  connectWhatsApp,
  disconnectWhatsApp,
  getSettings,
  getTeam,
  getWhatsApp,
  updateSettings,
  type AreaRule,
  type AssistantSettings,
  type OfficeDay,
  type TeamMember,
  type WhatsAppCheck,
  type WhatsAppStatus,
} from '@/api/assistant'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { formatDateTime } from '@/core/format'

/** Assistant settings (docs/assistant-plan.md, steps 5 and 6): how BaytReel words its replies, when the office is open, who gets leads, and the WhatsApp number. */
const { t, locale } = useI18n()

const days = ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'] as const

const loading = ref(true)
const errorKey = ref<string | null>(null)
const team = ref<TeamMember[]>([])

// Replies, office hours and routing.
const busy = ref(false)
const saved = ref(false)
const fieldErrors = ref<Record<string, string>>({})
const form = ref({
  greeting: '',
  signoff: '',
  assistantName: '',
  replyLanguage: 'auto' as AssistantSettings['replyLanguage'],
  autoReply: false,
  outOfHoursEn: '',
  outOfHoursAr: '',
  handoffEn: '',
  handoffAr: '',
  roundRobin: false,
})
const hours = ref<{ day: OfficeDay['day']; on: boolean; open: string; close: string }[]>([])
const codes = ref<{ code: string; userId: string }[]>([])
// For now leads go only to the agent whose code is in the REF. Set to true to show area rules and "share the rest evenly"
// again (their saved values are kept and still sent on save; the API has a matching flag, LeadRouter.ExtraRouting).
const EXTRA_ROUTING = false
const areas = ref<{ area: string; userId: string }[]>([])
const agents = ref<{ code: string; name: string; phone: string; optedOut: boolean }[]>([])
const alertPhone = ref('')
const alertPhoneOptedOut = ref(false)

function showSettings(s: AssistantSettings) {
  form.value = {
    greeting: s.greeting ?? '',
    signoff: s.signoff ?? '',
    assistantName: s.assistantName ?? '',
    replyLanguage: s.replyLanguage,
    autoReply: s.autoReply,
    outOfHoursEn: s.outOfHoursEn ?? '',
    outOfHoursAr: s.outOfHoursAr ?? '',
    handoffEn: s.handoffEn ?? '',
    handoffAr: s.handoffAr ?? '',
    roundRobin: s.roundRobin,
  }
  hours.value = days.map((d) => {
    const day = s.officeHours.find((h) => h.day === d)
    return { day: d, on: !!day?.open, open: day?.open ?? '09:00', close: day?.close ?? '17:00' }
  })
  codes.value = Object.entries(s.agentCodes).map(([code, userId]) => ({ code, userId }))
  areas.value = s.areaRules.map((r) => ({ ...r }))
  agents.value = (s.agents ?? []).map((a) => ({ code: a.code, name: a.name ?? '', phone: a.phone, optedOut: !!a.optedOut }))
  alertPhone.value = s.alertPhone ?? ''
  alertPhoneOptedOut.value = !!s.alertPhoneOptedOut
}

async function saveSettings() {
  busy.value = true
  saved.value = false
  errorKey.value = null
  fieldErrors.value = {}
  try {
    const officeHours: OfficeDay[] = hours.value.some((h) => h.on)
      ? hours.value.map((h) => ({ day: h.day, open: h.on ? h.open : null, close: h.on ? h.close : null }))
      : []
    const f = form.value
    showSettings(
      await updateSettings({
        greeting: f.greeting || null,
        signoff: f.signoff || null,
        assistantName: f.assistantName || null,
        replyLanguage: f.replyLanguage,
        officeHours,
        outOfHoursEn: f.outOfHoursEn || null,
        outOfHoursAr: f.outOfHoursAr || null,
        handoffEn: f.handoffEn || null,
        handoffAr: f.handoffAr || null,
        autoReply: f.autoReply,
        agentCodes: Object.fromEntries(
          codes.value.filter((c) => c.code.trim() && c.userId).map((c) => [c.code.trim(), c.userId]),
        ),
        areaRules: areas.value.filter((a) => a.area.trim() && a.userId) as AreaRule[],
        roundRobin: f.roundRobin,
        agents: agents.value
          .filter((a) => a.code.trim() || a.phone.trim())
          .map((a) => ({ code: a.code.trim(), name: a.name.trim() || null, phone: a.phone.trim() })),
        alertPhone: alertPhone.value.trim() || null,
      }),
    )
    saved.value = true
  } catch (e) {
    fieldErrors.value = fieldErrorKeys(e)
    if (!Object.keys(fieldErrors.value).length) errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

// The WhatsApp number.
const wa = ref<WhatsAppStatus | null>(null)
const waForm = ref({ phoneNumberId: '', businessAccountId: '', accessToken: '', appSecret: '' })
const waBusy = ref(false)
const waErrors = ref<Record<string, string>>({})
const waSaved = ref(false)

function showWhatsApp(s: WhatsAppStatus) {
  wa.value = s
  waForm.value = {
    phoneNumberId: s.phoneNumberId ?? '',
    businessAccountId: s.businessAccountId ?? '',
    accessToken: '',
    appSecret: '',
  }
}

async function saveWhatsApp() {
  waBusy.value = true
  waSaved.value = false
  errorKey.value = null
  waErrors.value = {}
  try {
    showWhatsApp(await connectWhatsApp({ ...waForm.value }))
    waSaved.value = true
  } catch (e) {
    waErrors.value = fieldErrorKeys(e)
    if (!Object.keys(waErrors.value).length) errorKey.value = errorMessageKey(e)
  } finally {
    waBusy.value = false
  }
}

const waCheck = ref<WhatsAppCheck | null>(null)

async function runWhatsAppCheck() {
  waBusy.value = true
  errorKey.value = null
  try {
    waCheck.value = await checkWhatsApp()
    showWhatsApp(await getWhatsApp())
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    waBusy.value = false
  }
}

async function removeWhatsApp() {
  waBusy.value = true
  errorKey.value = null
  try {
    await disconnectWhatsApp()
    showWhatsApp(await getWhatsApp())
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    waBusy.value = false
  }
}

onMounted(async () => {
  try {
    const [s, members, status] = await Promise.all([getSettings(), getTeam(), getWhatsApp()])
    team.value = members
    showSettings(s)
    showWhatsApp(status)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="settings">
    <p v-if="errorKey" class="error" role="alert" data-test="settings-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="wa">
      <form class="card form" data-test="wa-form" @submit.prevent="saveWhatsApp">
        <h3>{{ t('assistant.settings.whatsapp.title') }}</h3>
        <p class="muted small">{{ t('assistant.settings.whatsapp.hint') }}</p>
        <div class="field">
          <label for="wa-phone">{{ t('assistant.settings.whatsapp.phoneNumberId') }}</label>
          <input id="wa-phone" v-model="waForm.phoneNumberId" class="input" dir="ltr" inputmode="numeric" autocomplete="off" data-test="wa-phone-id" />
          <p v-if="waErrors.phoneNumberId" class="error">{{ t(waErrors.phoneNumberId) }}</p>
        </div>
        <div class="field">
          <label for="wa-waba">{{ t('assistant.settings.whatsapp.businessAccountId') }}</label>
          <input id="wa-waba" v-model="waForm.businessAccountId" class="input" dir="ltr" inputmode="numeric" autocomplete="off" />
          <p v-if="waErrors.businessAccountId" class="error">{{ t(waErrors.businessAccountId) }}</p>
        </div>
        <div class="field">
          <label for="wa-token">{{ t('assistant.settings.whatsapp.accessToken') }}</label>
          <input
            id="wa-token"
            v-model="waForm.accessToken"
            class="input"
            type="password"
            dir="ltr"
            autocomplete="off"
            :placeholder="wa.connected ? t('assistant.settings.whatsapp.keepSaved') : ''"
            data-test="wa-token"
          />
          <p v-if="waErrors.accessToken" class="error">{{ t(waErrors.accessToken) }}</p>
        </div>
        <div class="field">
          <label for="wa-secret">{{ t('assistant.settings.whatsapp.appSecret') }}</label>
          <input
            id="wa-secret"
            v-model="waForm.appSecret"
            class="input"
            type="password"
            dir="ltr"
            autocomplete="off"
            :placeholder="wa.connected ? t('assistant.settings.whatsapp.keepSaved') : ''"
            data-test="wa-secret"
          />
          <p v-if="waErrors.appSecret" class="error">{{ t(waErrors.appSecret) }}</p>
        </div>
        <div class="actions">
          <button type="submit" class="btn btn-primary" :disabled="waBusy" data-test="wa-save">
            {{ t('assistant.settings.whatsapp.save') }}
          </button>
          <button v-if="wa.connected" type="button" class="btn" :disabled="waBusy" data-test="wa-disconnect" @click="removeWhatsApp">
            {{ t('assistant.settings.whatsapp.disconnect') }}
          </button>
        </div>
        <p v-if="waSaved" class="muted" role="status">{{ t('assistant.settings.saved') }}</p>

        <div v-if="wa.connected" class="steps" data-test="wa-steps">
          <p class="muted small">{{ t('assistant.settings.whatsapp.pasteIntoMeta') }}</p>
          <div class="field">
            <label>{{ t('assistant.settings.whatsapp.callbackUrl') }}</label>
            <input class="input" dir="ltr" readonly :value="wa.webhookUrl ?? ''" data-test="wa-url" />
          </div>
          <div class="field">
            <label>{{ t('assistant.settings.whatsapp.verifyToken') }}</label>
            <input class="input" dir="ltr" readonly :value="wa.verifyToken ?? ''" data-test="wa-verify" />
          </div>
          <ul class="checklist">
            <li>✓ {{ t('assistant.settings.whatsapp.stepSaved') }}</li>
            <li data-test="wa-step-verified">
              {{ wa.webhookVerifiedAt ? '✓' : '○' }} {{ t('assistant.settings.whatsapp.stepVerified') }}
            </li>
            <li data-test="wa-step-message">
              {{ wa.lastInboundAt ? '✓' : '○' }} {{ t('assistant.settings.whatsapp.stepMessage') }}
              <span v-if="wa.lastInboundAt" class="muted small">{{ formatDateTime(wa.lastInboundAt, locale) }}</span>
            </li>
            <li data-test="wa-step-auto">{{ wa.autoReply ? '✓' : '○' }} {{ t('assistant.settings.whatsapp.stepAuto') }}</li>
          </ul>
          <div data-test="wa-diagnostics">
            <p class="small">
              <strong>{{ t('assistant.settings.whatsapp.lastCall') }}:</strong>
              <template v-if="wa.lastWebhookAt">
                {{ formatDateTime(wa.lastWebhookAt, locale) }} ·
                {{ t(`assistant.settings.whatsapp.result.${wa.lastWebhookResult}`) }}
              </template>
              <template v-else>{{ t('assistant.settings.whatsapp.noCall') }}</template>
            </p>
            <button type="button" class="btn" :disabled="waBusy" data-test="wa-check" @click="runWhatsAppCheck">
              {{ t('assistant.settings.whatsapp.check') }}
            </button>
            <ul v-if="waCheck" class="checklist" data-test="wa-check-result">
              <li data-test="wa-check-subscribed">
                {{ waCheck.subscribed ? '✓' : '✗' }} {{ t('assistant.settings.whatsapp.checkSubscribed') }}
                <bdi v-if="waCheck.subscribeError" class="muted small" dir="ltr">{{ waCheck.subscribeError }}</bdi>
              </li>
              <li data-test="wa-check-number">
                {{ waCheck.numberOk ? '✓' : '✗' }} {{ t('assistant.settings.whatsapp.checkNumber') }}
                <bdi v-if="waCheck.numberName" class="muted small" dir="ltr">{{ waCheck.numberName }}</bdi>
                <bdi v-if="waCheck.numberError" class="muted small" dir="ltr">{{ waCheck.numberError }}</bdi>
              </li>
            </ul>
          </div>
        </div>
      </form>

      <form class="card form" data-test="settings-form" @submit.prevent="saveSettings">
        <h3>{{ t('assistant.settings.replies.title') }}</h3>
        <label class="check">
          <input v-model="form.autoReply" type="checkbox" data-test="settings-auto" />
          <span>{{ t('assistant.settings.replies.auto') }}</span>
        </label>
        <p class="muted small">{{ t('assistant.settings.replies.autoHint') }}</p>
        <div class="field">
          <label for="s-lang">{{ t('assistant.settings.replies.language') }}</label>
          <select id="s-lang" v-model="form.replyLanguage" class="input">
            <option value="auto">{{ t('assistant.settings.replies.langAuto') }}</option>
            <option value="ar">{{ t('assistant.settings.replies.langAr') }}</option>
            <option value="en">{{ t('assistant.settings.replies.langEn') }}</option>
          </select>
        </div>
        <div class="field">
          <label for="s-name">{{ t('assistant.settings.replies.assistantName') }}</label>
          <input id="s-name" v-model="form.assistantName" class="input" dir="auto" maxlength="40" placeholder="Nour" data-test="settings-assistant-name" />
          <p class="muted small">{{ t('assistant.settings.replies.assistantNameHint') }}</p>
          <p v-if="fieldErrors.assistantName" class="error">{{ t(fieldErrors.assistantName) }}</p>
        </div>
        <div class="field">
          <label for="s-greeting">{{ t('assistant.settings.replies.greeting') }}</label>
          <input id="s-greeting" v-model="form.greeting" class="input" dir="auto" />
          <p v-if="fieldErrors.greeting" class="error">{{ t(fieldErrors.greeting) }}</p>
        </div>
        <div class="field">
          <label for="s-signoff">{{ t('assistant.settings.replies.signoff') }}</label>
          <input id="s-signoff" v-model="form.signoff" class="input" dir="auto" />
          <p v-if="fieldErrors.signoff" class="error">{{ t(fieldErrors.signoff) }}</p>
        </div>

        <h3>{{ t('assistant.settings.hours.title') }}</h3>
        <p class="muted small">{{ t('assistant.settings.hours.hint') }}</p>
        <div v-for="h in hours" :key="h.day" class="day">
          <label class="check">
            <input v-model="h.on" type="checkbox" :data-test="`hours-${h.day}`" />
            <span>{{ t(`assistant.settings.hours.days.${h.day}`) }}</span>
          </label>
          <template v-if="h.on">
            <input v-model="h.open" type="time" class="input time" dir="ltr" :aria-label="t('assistant.settings.hours.open')" />
            <input v-model="h.close" type="time" class="input time" dir="ltr" :aria-label="t('assistant.settings.hours.close')" />
          </template>
        </div>
        <p v-if="fieldErrors.officeHours" class="error">{{ t(fieldErrors.officeHours) }}</p>

        <h3>{{ t('assistant.settings.messages.title') }}</h3>
        <p class="muted small">{{ t('assistant.settings.messages.hint') }}</p>
        <div class="field">
          <label for="s-hand-en">{{ t('assistant.settings.messages.handoffEn') }}</label>
          <textarea id="s-hand-en" v-model="form.handoffEn" class="input" rows="2" dir="auto" />
        </div>
        <div class="field">
          <label for="s-hand-ar">{{ t('assistant.settings.messages.handoffAr') }}</label>
          <textarea id="s-hand-ar" v-model="form.handoffAr" class="input" rows="2" dir="auto" />
        </div>
        <div class="field">
          <label for="s-out-en">{{ t('assistant.settings.messages.closedEn') }}</label>
          <textarea id="s-out-en" v-model="form.outOfHoursEn" class="input" rows="2" dir="auto" />
        </div>
        <div class="field">
          <label for="s-out-ar">{{ t('assistant.settings.messages.closedAr') }}</label>
          <textarea id="s-out-ar" v-model="form.outOfHoursAr" class="input" rows="2" dir="auto" />
        </div>

        <h3>{{ t('assistant.settings.routing.title') }}</h3>
        <p class="muted small">{{ t('assistant.settings.routing.hint') }}</p>
        <div v-for="(c, i) in codes" :key="`c${i}`" class="rule">
          <input v-model="c.code" class="input code" dir="ltr" :aria-label="t('assistant.settings.routing.code')" :placeholder="t('assistant.settings.routing.code')" />
          <select v-model="c.userId" class="input" :aria-label="t('assistant.settings.routing.person')">
            <option v-for="m in team" :key="m.userId" :value="m.userId">{{ m.name }}</option>
          </select>
          <button type="button" class="btn" @click="codes.splice(i, 1)">{{ t('assistant.settings.routing.remove') }}</button>
        </div>
        <button type="button" class="btn" data-test="add-code" @click="codes.push({ code: '', userId: team[0]?.userId ?? '' })">
          {{ t('assistant.settings.routing.addCode') }}
        </button>
        <p v-if="fieldErrors.agentCodes" class="error">{{ t(fieldErrors.agentCodes) }}</p>

        <h3>{{ t('assistant.settings.agents.title') }}</h3>
        <p class="muted small">{{ t('assistant.settings.agents.hint') }}</p>
        <div v-for="(a, i) in agents" :key="`g${i}`" class="rule" data-test="agent-row">
          <input v-model="a.code" class="input code" dir="ltr" :aria-label="t('assistant.settings.agents.code')" :placeholder="t('assistant.settings.agents.code')" />
          <input v-model="a.name" class="input" dir="auto" :aria-label="t('assistant.settings.agents.name')" :placeholder="t('assistant.settings.agents.name')" />
          <input v-model="a.phone" class="input" dir="ltr" inputmode="tel" :aria-label="t('assistant.settings.agents.phone')" :placeholder="t('assistant.settings.agents.phone')" />
          <span v-if="a.optedOut" class="badge warn">{{ t('assistant.settings.agents.optedOut') }}</span>
          <button type="button" class="btn" @click="agents.splice(i, 1)">{{ t('assistant.settings.agents.remove') }}</button>
        </div>
        <button type="button" class="btn" data-test="add-agent" @click="agents.push({ code: '', name: '', phone: '', optedOut: false })">
          {{ t('assistant.settings.agents.add') }}
        </button>
        <p v-if="fieldErrors.agents" class="error">{{ t(fieldErrors.agents) }}</p>
        <div class="field">
          <label for="s-alert-phone">{{ t('assistant.settings.agents.officePhone') }}</label>
          <input id="s-alert-phone" v-model="alertPhone" class="input" dir="ltr" inputmode="tel" />
          <span v-if="alertPhoneOptedOut" class="badge warn">{{ t('assistant.settings.agents.optedOut') }}</span>
          <p v-if="fieldErrors.alertPhone" class="error">{{ t(fieldErrors.alertPhone) }}</p>
        </div>

        <template v-if="EXTRA_ROUTING">
        <div v-for="(a, i) in areas" :key="`a${i}`" class="rule">
          <input v-model="a.area" class="input" dir="auto" :aria-label="t('assistant.settings.routing.area')" :placeholder="t('assistant.settings.routing.area')" />
          <select v-model="a.userId" class="input" :aria-label="t('assistant.settings.routing.person')">
            <option v-for="m in team" :key="m.userId" :value="m.userId">{{ m.name }}</option>
          </select>
          <button type="button" class="btn" @click="areas.splice(i, 1)">{{ t('assistant.settings.routing.remove') }}</button>
        </div>
        <button type="button" class="btn" data-test="add-area" @click="areas.push({ area: '', userId: team[0]?.userId ?? '' })">
          {{ t('assistant.settings.routing.addArea') }}
        </button>
        <p v-if="fieldErrors.areaRules" class="error">{{ t(fieldErrors.areaRules) }}</p>

        <label class="check">
          <input v-model="form.roundRobin" type="checkbox" />
          <span>{{ t('assistant.settings.routing.roundRobin') }}</span>
        </label>
        </template>

        <button type="submit" class="btn btn-primary" :disabled="busy" data-test="settings-save">
          {{ t('assistant.settings.save') }}
        </button>
        <p v-if="saved" class="muted" role="status" data-test="settings-saved">{{ t('assistant.settings.saved') }}</p>
      </form>
    </template>
  </section>
</template>

<style scoped>
.settings {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.form {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.form h3 {
  margin: 8px 0 0;
}

.actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.check {
  display: flex;
  align-items: center;
  gap: 8px;
}

.day,
.rule {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.day .check {
  min-inline-size: 130px;
}

.time {
  inline-size: 120px;
}

.code {
  inline-size: 110px;
}

.rule select {
  flex: 1;
  min-inline-size: 140px;
}

.checklist {
  margin: 0;
  padding: 0;
  list-style: none;
}

.small {
  font-size: 13px;
}
</style>
