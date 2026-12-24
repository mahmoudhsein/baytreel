<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  disconnectSocialAccount,
  getSocialStatus,
  startSocialConnect,
  syncSocial,
  type SocialAccount,
  type SocialPlatform,
  type SocialStatus,
} from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import ConfirmDialog from '@/core/components/ConfirmDialog.vue'

/**
 * The agency's connected Facebook Pages and Instagram accounts. Zernio sends people back here after its connect page, so the page reads
 * what was connected as soon as it opens.
 */
const { t } = useI18n()
const status = ref<SocialStatus | null>(null)
const errorKey = ref<string | null>(null)
const busy = ref(false)
const removing = ref<SocialAccount | null>(null)
const label = (a: Pick<SocialAccount, 'name' | 'username'>) => a.name ?? a.username ?? ''

async function load() {
  errorKey.value = null
  try {
    // Reading Zernio's accounts also picks up pages that just connected, and pages that need reconnecting.
    status.value = await syncSocial()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
    try {
      status.value = await getSocialStatus()
    } catch {
      // The error above already says the page couldn't load; the list stays empty.
    }
  }
}

async function connect(platform: SocialPlatform) {
  busy.value = true
  errorKey.value = null
  try {
    const { authUrl } = await startSocialConnect(platform, `${window.location.origin}/studio/pages`)
    window.location.assign(authUrl)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
    busy.value = false
  }
}

async function disconnect() {
  const account = removing.value
  if (!account) return
  busy.value = true
  errorKey.value = null
  try {
    await disconnectSocialAccount(account.id)
    removing.value = null
    await load()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
    removing.value = null
  } finally {
    busy.value = false
  }
}

onMounted(load)
</script>

<template>
  <section class="pages stack">
    <RouterLink :to="{ name: 'studio-recent' }" class="btn" data-test="pages-back">{{ t('studio.share.back') }}</RouterLink>
    <p v-if="errorKey" class="error-text" role="alert" data-test="pages-error">{{ t(errorKey) }}</p>
    <div v-if="status" class="card stack">
      <ul v-if="status.accounts.length" class="list" data-test="pages-list">
        <li v-for="a in status.accounts" :key="a.id" class="item" data-test="pages-item">
          <span class="platform">{{ t(`studio.share.platform.${a.platform}`) }}</span>
          <span class="name">{{ label(a) }}</span>
          <span v-if="a.needsReconnect" class="error-text" data-test="pages-needs-reconnect">{{ t('studio.share.needsReconnect') }}</span>
          <button v-if="a.needsReconnect" type="button" class="btn" :disabled="busy" @click="connect(a.platform)">{{ t('studio.share.reconnect') }}</button>
          <button type="button" class="btn btn-danger" :disabled="busy" data-test="pages-disconnect" @click="removing = a">{{ t('studio.share.disconnect') }}</button>
        </li>
      </ul>
      <p v-else class="muted" data-test="pages-empty">{{ t('studio.share.none') }}</p>
      <div v-if="status.canConnect" class="row">
        <button type="button" class="btn btn-primary" :disabled="busy" data-test="pages-connect-facebook" @click="connect('facebook')">{{ t('studio.share.connect_facebook') }}</button>
        <button type="button" class="btn btn-primary" :disabled="busy" data-test="pages-connect-instagram" @click="connect('instagram')">{{ t('studio.share.connect_instagram') }}</button>
      </div>
      <p v-else class="muted" data-test="pages-unavailable">{{ t('studio.share.unavailable') }}</p>
    </div>
    <ConfirmDialog
      :open="removing !== null"
      :title="t('studio.share.disconnectTitle')"
      :message="t('studio.share.disconnectMessage', { page: removing ? label(removing) : '' })"
      :confirm-label="t('studio.share.disconnect')"
      :cancel-label="t('studio.share.cancel')"
      :busy="busy"
      @confirm="disconnect"
      @cancel="removing = null"
    />
  </section>
</template>

<style scoped>
.pages {
  max-inline-size: 36rem;
}

.list {
  margin: 0;
  padding: 0;
  list-style: none;
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.item,
.row {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}

.name {
  font-weight: 600;
}

.platform {
  color: var(--muted, #6b6558);
}
</style>
