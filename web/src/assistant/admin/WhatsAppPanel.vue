<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  checkWhatsApp,
  connectWhatsApp,
  disconnectWhatsApp,
  getWhatsApp,
  type WhatsAppCheck,
  type WhatsAppStatus,
} from '@/api/assistant'
import { errorMessageKey, applyApiError } from '@/api/errors'
import { formatDateTime } from '@/core/format'
import ZernioConnection from './ZernioConnection.vue'

/**
 * A platform admin's WhatsApp (Meta) setup for one agency: number details, the two values to paste into Meta,
 * and the checks. Agency staff never see this; the API answers them 404.
 */
const props = defineProps<{ agencyId: string; agencyName: string }>()
const emit = defineEmits<{ close: [] }>()
const { t, locale } = useI18n()

const wa = ref<WhatsAppStatus | null>(null)
const form = ref({ phoneNumberId: '', businessAccountId: '', accessToken: '', appSecret: '' })
const loading = ref(true)
const busy = ref(false)
const saved = ref(false)
const errorKey = ref<string | null>(null)
const errors = ref<Record<string, string>>({})
const check = ref<WhatsAppCheck | null>(null)
const marks = { pass: '✓', fail: '✗', skipped: '○' } as const
const checkItems = computed(() =>
  check.value
    ? ([
        { key: 'token', value: check.value.token },
        { key: 'number', value: check.value.number },
        { key: 'webhook', value: check.value.webhook },
      ] as const)
    : [],
)

function show(s: WhatsAppStatus) {
  wa.value = s
  form.value = {
    phoneNumberId: s.phoneNumberId ?? '',
    businessAccountId: s.businessAccountId ?? '',
    accessToken: '',
    appSecret: '',
  }
}

async function load() {
  loading.value = true
  errorKey.value = null
  check.value = null
  try {
    show(await getWhatsApp(props.agencyId))
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
}

watch(() => props.agencyId, load, { immediate: true })

async function run(action: () => Promise<void>) {
  busy.value = true
  saved.value = false
  errorKey.value = null
  errors.value = {}
  try {
    await action()
  } catch (e) {
    applyApiError(e, errors, errorKey)
  } finally {
    busy.value = false
  }
}

const save = () =>
  run(async () => {
    show(await connectWhatsApp(props.agencyId, { ...form.value }))
    saved.value = true
  })

const runCheck = () =>
  run(async () => {
    check.value = await checkWhatsApp(props.agencyId)
    show(await getWhatsApp(props.agencyId))
  })

const disconnect = () =>
  run(async () => {
    await disconnectWhatsApp(props.agencyId)
    check.value = null
    show(await getWhatsApp(props.agencyId))
  })
</script>

<template>
  <section class="stack panel" data-test="wa-panel">
    <ZernioConnection :agency-id="agencyId" />
    <div class="card stack">
      <div class="row">
        <h2 class="spacer">{{ t('assistant.admin.whatsapp.title', { agency: agencyName }) }}</h2>
        <button type="button" class="btn" @click="emit('close')">
          {{ t('admin.cancel') }}
        </button>
      </div>
      <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
      <p v-if="errorKey" class="banner banner-bad" role="alert" data-test="wa-error">{{ t(errorKey) }}</p>

      <form v-if="wa" id="wa-form" class="stack" data-test="wa-form" @submit.prevent="save">
        <div class="field">
          <label for="wa-phone">{{ t('assistant.admin.whatsapp.phoneNumberId') }}</label>
          <input id="wa-phone" v-model="form.phoneNumberId" class="input" dir="ltr" inputmode="numeric" autocomplete="off" data-test="wa-phone-id" />
          <p v-if="errors.phoneNumberId" class="error-text">{{ t(errors.phoneNumberId) }}</p>
        </div>
        <div class="field">
          <label for="wa-waba">{{ t('assistant.admin.whatsapp.businessAccountId') }}</label>
          <input id="wa-waba" v-model="form.businessAccountId" class="input" dir="ltr" inputmode="numeric" autocomplete="off" />
          <p v-if="errors.businessAccountId" class="error-text">{{ t(errors.businessAccountId) }}</p>
        </div>
        <div class="field">
          <label for="wa-token">{{ t('assistant.admin.whatsapp.accessToken') }}</label>
          <input id="wa-token" v-model="form.accessToken" class="input" type="password" dir="ltr" autocomplete="off" data-test="wa-token" />
          <p v-if="errors.accessToken" class="error-text">{{ t(errors.accessToken) }}</p>
        </div>
        <div class="field">
          <label for="wa-secret">{{ t('assistant.admin.whatsapp.appSecret') }}</label>
          <input id="wa-secret" v-model="form.appSecret" class="input" type="password" dir="ltr" autocomplete="off" data-test="wa-secret" />
          <p v-if="errors.appSecret" class="error-text">{{ t(errors.appSecret) }}</p>
        </div>
      </form>

      <div v-if="wa?.connected" class="stack" data-test="wa-steps">
        <div class="field">
          <label>{{ t('assistant.admin.whatsapp.callbackUrl') }}</label>
          <input class="input" dir="ltr" readonly :value="wa.webhookUrl ?? ''" data-test="wa-url" />
        </div>
        <div class="field">
          <label>{{ t('assistant.admin.whatsapp.verifyToken') }}</label>
          <input class="input" dir="ltr" readonly :value="wa.verifyToken ?? ''" data-test="wa-verify" />
        </div>
        <ul class="checklist">
          <li>✓ {{ t('assistant.admin.whatsapp.stepSaved') }}</li>
          <li data-test="wa-step-verified">{{ wa.webhookVerifiedAt ? '✓' : '○' }} {{ t('assistant.admin.whatsapp.stepVerified') }}</li>
          <li data-test="wa-step-message">
            {{ wa.lastInboundAt ? '✓' : '○' }} {{ t('assistant.admin.whatsapp.stepMessage') }}
            <span v-if="wa.lastInboundAt" class="muted small">{{ formatDateTime(wa.lastInboundAt, locale) }}</span>
          </li>
        </ul>
        <p class="small" data-test="wa-diagnostics">
          <strong>{{ t('assistant.admin.whatsapp.lastCall') }}:</strong>
          <template v-if="wa.lastWebhookAt">
            {{ formatDateTime(wa.lastWebhookAt, locale) }} ·
            {{ t(`assistant.admin.whatsapp.result.${wa.lastWebhookResult}`) }}
          </template>
          <template v-else>{{ t('assistant.admin.whatsapp.noCall') }}</template>
        </p>
        <ul v-if="check" class="checklist" data-test="wa-check-result">
          <li v-for="item in checkItems" :key="item.key" :data-test="`wa-check-${item.key}`" :data-status="item.value.status">
            <span aria-hidden="true">{{ marks[item.value.status] }}</span>
            {{ t(`assistant.admin.whatsapp.test.${item.key}`) }}:
            <strong>{{ t(`assistant.admin.whatsapp.test.${item.value.status}`) }}</strong>
            <template v-if="item.value.reason"> · {{ t(`assistant.admin.whatsapp.reason.${item.value.reason}`) }}</template>
            <bdi v-if="item.key === 'number' && check.numberName" class="muted small" dir="ltr">{{ check.numberName }}</bdi>
            <bdi v-if="item.value.detail" class="muted small" dir="ltr">{{ item.value.detail }}</bdi>
          </li>
        </ul>
      </div>
      <p v-if="saved" class="muted" role="status" data-test="wa-saved">{{ t('assistant.admin.whatsapp.saved') }}</p>
    </div>

    <div v-if="wa" class="actions">
      <button type="submit" form="wa-form" class="btn btn-primary" :disabled="busy" data-test="wa-save">
        {{ t('assistant.admin.whatsapp.save') }}
      </button>
      <button v-if="wa.connected" type="button" class="btn" :disabled="busy" data-test="wa-check" @click="runCheck">
        {{ t('assistant.admin.whatsapp.testConnection') }}
      </button>
      <button v-if="wa.connected" type="button" class="btn" :disabled="busy" data-test="wa-disconnect" @click="disconnect">
        {{ t('assistant.admin.whatsapp.disconnect') }}
      </button>
    </div>
  </section>
</template>

<style scoped>
.actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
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
