<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  getSettings,
  getTeam,
  disconnectZernioOwn,
  finishZernioConnect,
  getWhatsAppStatus,
  getZernioStatus,
  startZernioConnect,
  updateSettings,
  type StaffZernioStatus,
  type AreaRule,
  type AssistantSettings,
  type TeamMember,
} from '@/api/assistant'
import { errorMessageKey, applyApiError } from '@/api/errors'

/** Assistant settings (docs/assistant-plan.md, step 5): how BaytReel words its replies, who gets leads. */
const { t } = useI18n()

const loading = ref(true)
const errorKey = ref<string | null>(null)
const team = ref<TeamMember[]>([])
// Staff only learn whether WhatsApp works; the Meta details are a platform admin's.
const whatsAppConnected = ref<boolean | null>(null)
// The agency's own connection through Zernio: the button, the number and Disconnect.
const zernio = ref<StaffZernioStatus | null>(null)
const connectBusy = ref(false)
const connectErrorKey = ref<string | null>(null)

/** Zernio's connect page returns here with the new account in the address; the sealed token says which agency started it. */
async function finishConnectIfReturned() {
  const params = new URLSearchParams(window.location.search)
  const state = params.get('zernioState')
  if (!state) return
  const accountId = params.get('accountId')
  const failed = params.get('error') !== null || params.get('connected') !== 'whatsapp' || !accountId
  window.history.replaceState({}, '', window.location.pathname)
  if (failed || !accountId) {
    connectErrorKey.value = 'errors.zernio_connect_failed'
    return
  }
  try {
    zernio.value = await finishZernioConnect({ state, zernioAccountId: accountId, phoneNumber: params.get('username') })
  } catch (e) {
    connectErrorKey.value = errorMessageKey(e)
  }
}

async function connectWhatsApp() {
  connectBusy.value = true
  connectErrorKey.value = null
  try {
    const link = await startZernioConnect(`${window.location.origin}${window.location.pathname}`)
    window.location.assign(link.authUrl)
  } catch (e) {
    connectErrorKey.value = errorMessageKey(e)
  } finally {
    connectBusy.value = false
  }
}

async function disconnectWhatsApp() {
  connectBusy.value = true
  connectErrorKey.value = null
  try {
    await disconnectZernioOwn()
    zernio.value = await getZernioStatus()
    whatsAppConnected.value = false
  } catch (e) {
    connectErrorKey.value = errorMessageKey(e)
  } finally {
    connectBusy.value = false
  }
}

// Replies and routing.
const busy = ref(false)
const saved = ref(false)
const fieldErrors = ref<Record<string, string>>({})
const form = ref({
  greeting: '',
  assistantName: '',
  roundRobin: false,
})
// For now leads go only to the agent whose code is in the REF. Set to true to show area rules and "share the rest evenly"
// again (their saved values are kept and still sent on save; the API has a matching flag, LeadRouter.ExtraRouting).
const EXTRA_ROUTING = false
const areas = ref<{ area: string; userId: string }[]>([])

function showSettings(s: AssistantSettings) {
  form.value = {
    greeting: s.greeting ?? '',
    assistantName: s.assistantName ?? '',
    roundRobin: s.roundRobin,
  }
  areas.value = s.areaRules.map((r) => ({ ...r }))
}

async function saveSettings() {
  busy.value = true
  saved.value = false
  errorKey.value = null
  fieldErrors.value = {}
  try {
    const f = form.value
    showSettings(
      await updateSettings({
        greeting: f.greeting || null,
        assistantName: f.assistantName || null,
        areaRules: areas.value.filter((a) => a.area.trim() && a.userId) as AreaRule[],
        roundRobin: f.roundRobin,
      }),
    )
    saved.value = true
  } catch (e) {
    applyApiError(e, fieldErrors, errorKey)
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  try {
    const [s, members] = await Promise.all([getSettings(), getTeam()])
    team.value = members
    showSettings(s)
    // The status is secondary: if it cannot be read, the page simply shows no status.
    await finishConnectIfReturned()
    zernio.value = await getZernioStatus().catch(() => null) // secondary: without it the page just has no Connect button
    whatsAppConnected.value = zernio.value?.connected
      ? true
      : await getWhatsAppStatus().then((w) => w.connected, () => null)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="settings">
    <p v-if="errorKey" class="error-text" role="alert" data-test="settings-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else>
      <div v-if="whatsAppConnected !== null || zernio" class="card form" data-test="wa-card">
        <p v-if="whatsAppConnected !== null" data-test="wa-status">
          <span class="badge" :class="whatsAppConnected ? 'badge-ok' : 'badge-amber'">
            {{ t(whatsAppConnected ? 'assistant.settings.whatsapp.connected' : 'assistant.settings.whatsapp.notConnected') }}
          </span>
          <bdi v-if="zernio?.phoneNumber" dir="ltr" data-test="wa-phone">{{ zernio.phoneNumber }}</bdi>
        </p>
        <p v-if="connectErrorKey" class="error-text" role="alert" data-test="wa-connect-error">{{ t(connectErrorKey) }}</p>
        <div v-if="zernio" class="actions">
          <button
            v-if="!zernio.connected && zernio.canConnect"
            type="button"
            class="btn btn-primary"
            :disabled="connectBusy"
            data-test="wa-connect"
            @click="connectWhatsApp"
          >
            {{ t('assistant.settings.whatsapp.connect') }}
          </button>
          <button
            v-if="zernio.connected"
            type="button"
            class="btn btn-danger"
            :disabled="connectBusy"
            data-test="wa-disconnect"
            @click="disconnectWhatsApp"
          >
            {{ t('assistant.settings.whatsapp.disconnect') }}
          </button>
        </div>
      </div>
      <form class="card form" data-test="settings-form" @submit.prevent="saveSettings">
        <div class="field">
          <label for="s-name">{{ t('assistant.settings.replies.assistantName') }}</label>
          <input id="s-name" v-model="form.assistantName" class="input" dir="auto" maxlength="40" data-test="settings-assistant-name" />
          <p v-if="fieldErrors.assistantName" class="error-text">{{ t(fieldErrors.assistantName) }}</p>
        </div>
        <div class="field">
          <label for="s-greeting">{{ t('assistant.settings.replies.greeting') }}</label>
          <input id="s-greeting" v-model="form.greeting" class="input" dir="auto" data-test="settings-greeting" />
          <p v-if="fieldErrors.greeting" class="error-text">{{ t(fieldErrors.greeting) }}</p>
        </div>

        <template v-if="EXTRA_ROUTING">
        <h3>{{ t('assistant.settings.routing.title') }}</h3>
        <div v-for="(a, i) in areas" :key="`a${i}`" class="rule">
          <input v-model="a.area" class="input" dir="auto" :aria-label="t('assistant.settings.routing.area')" />
          <select v-model="a.userId" class="input" :aria-label="t('assistant.settings.routing.person')">
            <option v-for="m in team" :key="m.userId" :value="m.userId">{{ m.name }}</option>
          </select>
          <button type="button" class="btn btn-danger" @click="areas.splice(i, 1)">{{ t('assistant.settings.routing.remove') }}</button>
        </div>
        <button type="button" class="btn btn-primary" data-test="add-area" @click="areas.push({ area: '', userId: team[0]?.userId ?? '' })">
          {{ t('assistant.settings.routing.addArea') }}
        </button>
        <p v-if="fieldErrors.areaRules" class="error-text">{{ t(fieldErrors.areaRules) }}</p>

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
.actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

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

.rule {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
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
