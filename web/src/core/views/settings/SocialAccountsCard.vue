<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  disconnectZernioOwn,
  finishZernioConnect,
  getWhatsAppStatus,
  getZernioStatus,
  startZernioConnect,
  type StaffZernioStatus,
} from '@/api/assistant'
import {
  disconnectSocialAccount,
  startSocialConnect,
  syncSocial,
  type SocialAccount,
  type SocialPlatform,
  type SocialStatus,
} from '@/api/studio'
import { ApiError } from '@/api/client'
import { errorMessageKey } from '@/api/errors'
import ConfirmDialog from '@/core/components/ConfirmDialog.vue'

/**
 * The one place an agency connects its WhatsApp number, Instagram account and Facebook Pages (all through Zernio). Everywhere else
 * that needs an account sends people here. Zernio's connect page returns to this page, which then reads what was connected.
 */
const { t } = useI18n()

const PLATFORMS: SocialPlatform[] = ['instagram', 'facebook']
const returnUrl = () => `${window.location.origin}/settings/social`

const loading = ref(true)
const busy = ref(false)
const errorKey = ref<string | null>(null)
/** Null while unknown or when the product is off for this agency (the API answers 404), which hides its rows. */
const whatsApp = ref<StaffZernioStatus | null>(null)
const whatsAppOn = ref(false)
/** A direct Meta connection (set up by a platform admin) works too, but only a Zernio one can be disconnected here. */
const whatsAppDirect = ref(false)
const social = ref<SocialStatus | null>(null)
const removing = ref<{ kind: 'whatsapp' } | { kind: 'social'; account: SocialAccount } | null>(null)

const accountsOf = (platform: SocialPlatform) => (social.value?.accounts ?? []).filter((a) => a.platform === platform)
const label = (a: Pick<SocialAccount, 'name' | 'username'>) => a.name ?? a.username ?? ''
const removingName = computed(() =>
  removing.value?.kind === 'social' ? label(removing.value.account) : t('settings.social.whatsapp'),
)

/** A product that is switched off for the agency answers 404: its rows are simply not shown. */
function isOff(e: unknown) {
  return e instanceof ApiError && e.status === 404
}

/** Zernio's WhatsApp connect page returns with the new account in the address; the sealed token says which agency started it. */
async function finishWhatsAppIfReturned() {
  const params = new URLSearchParams(window.location.search)
  const state = params.get('zernioState')
  if (!state) return
  const accountId = params.get('accountId')
  const failed = params.get('error') !== null || params.get('connected') !== 'whatsapp' || !accountId
  window.history.replaceState({}, '', window.location.pathname)
  if (failed || !accountId) {
    errorKey.value = 'errors.zernio_connect_failed'
    return
  }
  try {
    whatsApp.value = await finishZernioConnect({ state, zernioAccountId: accountId, phoneNumber: params.get('username') })
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  }
}

async function loadWhatsApp() {
  try {
    const status = await getZernioStatus()
    whatsApp.value = status
    whatsAppOn.value = true
    whatsAppDirect.value = status.connected
      ? false
      : await getWhatsAppStatus().then((w) => w.connected, () => false) // secondary: without it the row says not connected
  } catch (e) {
    whatsAppOn.value = false
    if (!isOff(e)) errorKey.value = errorMessageKey(e)
  }
}

async function loadSocial() {
  try {
    // Reading Zernio's accounts also picks up pages that just connected, and pages that need reconnecting.
    social.value = await syncSocial()
  } catch (e) {
    social.value = null
    if (!isOff(e)) errorKey.value = errorMessageKey(e)
  }
}

async function load() {
  errorKey.value = null
  await finishWhatsAppIfReturned()
  await Promise.all([loadWhatsApp(), loadSocial()])
}

async function connectWhatsApp() {
  busy.value = true
  errorKey.value = null
  try {
    const link = await startZernioConnect(returnUrl())
    window.location.assign(link.authUrl)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
    busy.value = false
  }
}

async function connectSocial(platform: SocialPlatform) {
  busy.value = true
  errorKey.value = null
  try {
    const { authUrl } = await startSocialConnect(platform, returnUrl())
    window.location.assign(authUrl)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
    busy.value = false
  }
}

async function confirmRemove() {
  const target = removing.value
  if (!target) return
  busy.value = true
  errorKey.value = null
  try {
    if (target.kind === 'whatsapp') await disconnectZernioOwn()
    else await disconnectSocialAccount(target.account.id)
    removing.value = null
    await load()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
    removing.value = null
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  await load()
  loading.value = false
})
</script>

<template>
  <div class="card stack" data-test="social-card">
    <h3 class="heading">{{ t('settings.social.title') }}</h3>
    <p v-if="loading" class="muted">…</p>
    <template v-else>
      <p v-if="errorKey" class="error-text" role="alert" data-test="social-error">{{ t(errorKey) }}</p>

      <div v-if="whatsAppOn && whatsApp" class="account" data-test="social-whatsapp">
        <span class="platform">{{ t('settings.social.whatsapp') }}</span>
        <span class="badge" :class="whatsApp.connected || whatsAppDirect ? 'badge-ok' : 'badge-amber'" data-test="wa-status">
          {{ t(whatsApp.connected || whatsAppDirect ? 'settings.social.connected' : 'settings.social.notConnected') }}
        </span>
        <bdi v-if="whatsApp.phoneNumber" dir="ltr" data-test="wa-phone">{{ whatsApp.phoneNumber }}</bdi>
        <button
          v-if="!whatsApp.connected && !whatsAppDirect && whatsApp.canConnect"
          type="button"
          class="btn btn-primary"
          :disabled="busy"
          data-test="wa-connect"
          @click="connectWhatsApp"
        >
          {{ t('settings.social.connect') }}
        </button>
        <button
          v-if="whatsApp.connected"
          type="button"
          class="btn btn-danger"
          :disabled="busy"
          data-test="wa-disconnect"
          @click="removing = { kind: 'whatsapp' }"
        >
          {{ t('settings.social.disconnect') }}
        </button>
      </div>

      <template v-if="social">
        <div v-for="platform in PLATFORMS" :key="platform" class="group" :data-test="`social-${platform}`">
          <div v-for="a in accountsOf(platform)" :key="a.id" class="account" data-test="social-account">
            <span class="platform">{{ t(`settings.social.${platform}`) }}</span>
            <span class="name">{{ label(a) }}</span>
            <span v-if="a.needsReconnect" class="badge badge-amber" data-test="social-needs-reconnect">{{ t('settings.social.needsReconnect') }}</span>
            <button v-if="a.needsReconnect" type="button" class="btn btn-primary" :disabled="busy" @click="connectSocial(platform)">
              {{ t('settings.social.reconnect') }}
            </button>
            <button type="button" class="btn btn-danger" :disabled="busy" data-test="social-disconnect" @click="removing = { kind: 'social', account: a }">
              {{ t('settings.social.disconnect') }}
            </button>
          </div>
          <div v-if="accountsOf(platform).length === 0" class="account" data-test="social-empty">
            <span class="platform">{{ t(`settings.social.${platform}`) }}</span>
            <span class="badge badge-amber">{{ t('settings.social.notConnected') }}</span>
            <button v-if="social.canConnect" type="button" class="btn btn-primary" :disabled="busy" :data-test="`social-connect-${platform}`" @click="connectSocial(platform)">
              {{ t('settings.social.connect') }}
            </button>
          </div>
          <button
            v-else-if="social.canConnect"
            type="button"
            class="btn"
            :disabled="busy"
            :data-test="`social-add-${platform}`"
            @click="connectSocial(platform)"
          >
            {{ t('settings.social.add') }}
          </button>
        </div>
      </template>
    </template>
    <ConfirmDialog
      :open="removing !== null"
      :title="t('settings.social.disconnectTitle')"
      :message="t('settings.social.disconnectMessage', { account: removingName })"
      :confirm-label="t('settings.social.disconnect')"
      :cancel-label="t('settings.social.cancel')"
      :busy="busy"
      @confirm="confirmRemove"
      @cancel="removing = null"
    />
  </div>
</template>

<style scoped>
.heading {
  margin: 0;
  font-size: 1rem;
}

.group {
  display: flex;
  flex-direction: column;
  gap: 8px;
  align-items: flex-start;
}

.account {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}

.platform {
  min-inline-size: 5.5rem;
  color: var(--muted, #6b6558);
}

.name {
  font-weight: 600;
}
</style>
