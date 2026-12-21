<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { connectZernio, disconnectZernio, getZernio, zernioConnectLink, type ZernioStatus } from '@/api/assistant'
import { applyApiError } from '@/api/errors'
import { formatDateTime } from '@/core/format'

/**
 * A platform admin's WhatsApp connection through Zernio for one agency: the Zernio account id (saved by hand, or filled in when
 * Zernio sends the admin back from its connect page), and what the server and the webhook have seen so far.
 */
const props = defineProps<{ agencyId: string }>()
const { t, locale } = useI18n()

const status = ref<ZernioStatus | null>(null)
const form = ref({ zernioAccountId: '', phoneNumber: '' })
const busy = ref(false)
const saved = ref(false)
const errorKey = ref<string | null>(null)
const errors = ref<Record<string, string>>({})

function show(s: ZernioStatus) {
  status.value = s
  form.value = { zernioAccountId: s.zernioAccountId ?? '', phoneNumber: s.phoneNumber ?? '' }
}

async function run(action: () => Promise<void>) {
  busy.value = true
  saved.value = false
  errorKey.value = null
  errors.value = {}
  try {
    await action()
  } catch (e) {
    applyApiError(e, errors, errorKey, ['zernioAccountId', 'phoneNumber'])
  } finally {
    busy.value = false
  }
}

/** Where Zernio sends the admin back: this page, with the agency named so its panel opens again. */
const returnUrl = () => `${window.location.origin}/admin/agencies?zernioAgency=${encodeURIComponent(props.agencyId)}`

async function load() {
  await run(async () => {
    show(await getZernio(props.agencyId))
    // Back from Zernio's connect page: it adds the new account id to the address.
    const params = new URLSearchParams(window.location.search)
    const accountId = params.get('accountId')
    if (params.get('connected') === 'whatsapp' && params.get('zernioAgency') === props.agencyId && accountId) {
      show(await connectZernio(props.agencyId, { zernioAccountId: accountId, phoneNumber: form.value.phoneNumber }))
      saved.value = true
    }
  })
}

watch(() => props.agencyId, load, { immediate: true })

const save = () =>
  run(async () => {
    show(await connectZernio(props.agencyId, { ...form.value }))
    saved.value = true
  })

const connect = () =>
  run(async () => {
    const link = await zernioConnectLink(props.agencyId, returnUrl())
    window.location.assign(link.authUrl)
  })

const disconnect = () =>
  run(async () => {
    await disconnectZernio(props.agencyId)
    show(await getZernio(props.agencyId))
  })
</script>

<template>
  <div class="card stack" data-test="zernio-card">
    <h3>{{ t('assistant.admin.zernio.title') }}</h3>
    <p v-if="errorKey" class="error-text" role="alert" data-test="zernio-error">{{ t(errorKey) }}</p>

    <form v-if="status" id="zernio-form" class="stack" @submit.prevent="save">
      <div class="field">
        <label for="zernio-account">{{ t('assistant.admin.zernio.accountId') }}</label>
        <input id="zernio-account" v-model="form.zernioAccountId" class="input" dir="ltr" autocomplete="off" data-test="zernio-account" />
        <p v-if="errors.zernioAccountId" class="error-text">{{ t(errors.zernioAccountId) }}</p>
      </div>
      <div class="field">
        <label for="zernio-phone">{{ t('assistant.admin.zernio.phone') }}</label>
        <input id="zernio-phone" v-model="form.phoneNumber" class="input" dir="ltr" inputmode="tel" autocomplete="off" data-test="zernio-phone" />
        <p v-if="errors.phoneNumber" class="error-text">{{ t(errors.phoneNumber) }}</p>
      </div>
    </form>

    <div v-if="status" class="stack" data-test="zernio-steps">
      <div class="field">
        <label>{{ t('assistant.admin.zernio.webhookUrl') }}</label>
        <input class="input" dir="ltr" readonly :value="status.webhookUrl" data-test="zernio-url" />
      </div>
      <ul class="checklist">
        <li data-test="zernio-step-key">{{ status.apiConfigured ? '✓' : '○' }} {{ t('assistant.admin.zernio.stepKey') }}</li>
        <li data-test="zernio-step-secret">{{ status.webhookConfigured ? '✓' : '○' }} {{ t('assistant.admin.zernio.stepSecret') }}</li>
        <li data-test="zernio-step-saved">{{ status.connected ? '✓' : '○' }} {{ t('assistant.admin.zernio.stepSaved') }}</li>
        <li data-test="zernio-step-message">
          {{ status.lastInboundAt ? '✓' : '○' }} {{ t('assistant.admin.zernio.stepMessage') }}
          <span v-if="status.lastInboundAt" class="muted small">{{ formatDateTime(status.lastInboundAt, locale) }}</span>
        </li>
      </ul>
      <p v-if="status.connected" class="small" data-test="zernio-diagnostics">
        <strong>{{ t('assistant.admin.zernio.lastCall') }}:</strong>
        <template v-if="status.lastWebhookAt">
          {{ formatDateTime(status.lastWebhookAt, locale) }} ·
          {{ t(`assistant.admin.zernio.result.${status.lastWebhookResult}`) }}
        </template>
        <template v-else>{{ t('assistant.admin.zernio.noCall') }}</template>
      </p>
      <p v-if="status.lastPayloadShape" class="small" data-test="zernio-shape">
        <strong>{{ t('assistant.admin.zernio.payloadShape') }}:</strong>
        <bdi dir="ltr">{{ status.lastPayloadShape }}</bdi>
      </p>
    </div>
    <div v-if="status?.connected" class="stack small" data-test="zernio-trace">
      <p data-test="zernio-last-send">
        <strong>{{ t('assistant.admin.zernio.lastSend') }}:</strong>
        <template v-if="status.lastSendAt">
          {{ formatDateTime(status.lastSendAt, locale) }} ·
          <template v-if="status.lastSendResult === 'sent'">{{ t('assistant.admin.zernio.sendSent') }}</template>
          <template v-else>
            {{ t('assistant.admin.zernio.sendFailed') }}
            <bdi dir="ltr">{{ (status.lastSendResult ?? '').replace('failed:', '').replace(':', ' · ') }}</bdi>
          </template>
        </template>
        <template v-else>{{ t('assistant.admin.zernio.noSend') }}</template>
      </p>
      <p v-if="status.lastLead" data-test="zernio-last-lead">
        <strong>{{ t('assistant.admin.zernio.lastLead') }}:</strong>
        {{ formatDateTime(status.lastLead.at, locale) }} ·
        {{ t(`assistant.admin.zernio.search.${status.lastLead.searchState}`) }}
        <bdi v-if="status.lastLead.searchError" dir="ltr">({{ status.lastLead.searchError }})</bdi> ·
        {{ t(`assistant.admin.zernio.reply.${status.lastLead.reply}`) }}
        <bdi v-if="status.lastLead.replyError" dir="ltr">({{ status.lastLead.replyError }})</bdi>
        <bdi v-if="status.lastLead.why" dir="ltr" data-test="zernio-lead-why">· {{ status.lastLead.why }}</bdi>
      </p>
    </div>
    <p v-if="saved" class="muted" role="status" data-test="zernio-saved">{{ t('assistant.admin.zernio.saved') }}</p>

    <div v-if="status" class="actions">
      <button type="submit" form="zernio-form" class="btn btn-primary" :disabled="busy" data-test="zernio-save">
        {{ t('assistant.admin.zernio.save') }}
      </button>
      <button type="button" class="btn" :disabled="busy" data-test="zernio-connect" @click="connect">
        {{ t('assistant.admin.zernio.connect') }}
      </button>
      <button v-if="status.connected" type="button" class="btn" :disabled="busy" data-test="zernio-disconnect" @click="disconnect">
        {{ t('assistant.admin.zernio.disconnect') }}
      </button>
    </div>
  </div>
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
