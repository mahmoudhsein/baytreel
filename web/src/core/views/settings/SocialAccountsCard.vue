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
import AppIcon from '@/core/components/AppIcon.vue'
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
      <ul class="rows">
        <li v-if="whatsAppOn && whatsApp" class="row" data-test="social-whatsapp">
          <span class="tile"><AppIcon name="chat" /></span>
          <span class="who">
            <span class="platform">{{ t('settings.social.whatsapp') }}</span>
            <bdi v-if="whatsApp.phoneNumber" class="detail" dir="ltr" data-test="wa-phone">{{ whatsApp.phoneNumber }}</bdi>
          </span>
          <span class="side">
            <span class="badge state" :class="whatsApp.connected || whatsAppDirect ? 'badge-ok' : 'badge-amber'" data-test="wa-status">
              {{ t(whatsApp.connected || whatsAppDirect ? 'settings.social.connected' : 'settings.social.notConnected') }}
            </span>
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
          </span>
        </li>

        <template v-if="social">
          <template v-for="platform in PLATFORMS" :key="platform">
            <li v-for="a in accountsOf(platform)" :key="a.id" class="row" :data-test="`social-${platform}`">
              <span class="tile"><AppIcon :name="platform" /></span>
              <span class="who">
                <span class="platform">{{ t(`settings.social.${platform}`) }}</span>
                <bdi class="detail" dir="auto" data-test="social-account">{{ label(a) }}</bdi>
              </span>
              <span class="side">
                <span class="badge state" :class="a.needsReconnect ? 'badge-amber' : 'badge-ok'" :data-test="a.needsReconnect ? 'social-needs-reconnect' : undefined">
                  {{ t(a.needsReconnect ? 'settings.social.needsReconnect' : 'settings.social.connected') }}
                </span>
                <button v-if="a.needsReconnect" type="button" class="btn btn-primary" :disabled="busy" @click="connectSocial(platform)">
                  {{ t('settings.social.reconnect') }}
                </button>
                <button type="button" class="btn btn-danger" :disabled="busy" data-test="social-disconnect" @click="removing = { kind: 'social', account: a }">
                  {{ t('settings.social.disconnect') }}
                </button>
              </span>
            </li>
            <li v-if="accountsOf(platform).length === 0" class="row" :data-test="`social-${platform}`">
              <span class="tile"><AppIcon :name="platform" /></span>
              <span class="who">
                <span class="platform">{{ t(`settings.social.${platform}`) }}</span>
              </span>
              <span class="side">
                <span class="badge state badge-amber" data-test="social-empty">{{ t('settings.social.notConnected') }}</span>
                <button
                  v-if="social.canConnect"
                  type="button"
                  class="btn btn-primary"
                  :disabled="busy"
                  :data-test="`social-connect-${platform}`"
                  @click="connectSocial(platform)"
                >
                  {{ t('settings.social.connect') }}
                </button>
              </span>
            </li>
          </template>
        </template>
      </ul>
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

.rows {
  margin: 0;
  padding: 0;
  list-style: none;
}

/* One row per account: icon, name and the connected account, then the status and the action, in the same columns on every row. */
.row {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: center;
  gap: 12px;
  padding-block: 14px;
  border-block-start: 1px solid var(--line2);
}

.row:first-child {
  border-block-start: 0;
  padding-block-start: 4px;
}

.tile {
  display: grid;
  place-items: center;
  inline-size: 40px;
  block-size: 40px;
  border-radius: var(--radius-sm);
  background: var(--slate-tint);
  color: var(--slate);
}

.who {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
}

.platform {
  font-weight: 600;
}

.detail {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: var(--soft);
  font-size: 0.875rem;
}

.side {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
  align-items: center;
  justify-content: flex-end;
}

.state {
  inline-size: 8.5rem;
  text-align: center;
}

@media (max-width: 560px) {
  /* Phone: the status and the action drop under the name, status first, action at the end. */
  .side {
    grid-column: 1 / -1;
    justify-content: space-between;
  }

  .state {
    inline-size: auto;
    min-inline-size: 8.5rem;
  }
}
</style>
