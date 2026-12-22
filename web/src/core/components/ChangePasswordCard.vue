<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { changePassword } from '@/api/auth'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Changes the signed-in person's password: after a temporary one from BaytReel, or any time. A platform
 * admin who signs in with an emailed code sets their first password here without a current one.
 */
const { t } = useI18n()
const auth = useAuthStore()

const open = ref(false)
const form = reactive({ current: '', next: '' })
const busy = ref(false)
const saved = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const needsCurrent = computed(() => auth.me?.hasPassword !== false)

function toggle() {
  open.value = !open.value
  saved.value = false
  errorKey.value = null
  fieldErrors.value = {}
}

async function save() {
  busy.value = true
  errorKey.value = null
  fieldErrors.value = {}
  saved.value = false
  try {
    await changePassword(form.current, form.next)
    form.current = ''
    form.next = ''
    saved.value = true
    open.value = false
    if (auth.me) auth.me.hasPassword = true
  } catch (error) {
    fieldErrors.value = fieldErrorKeys(error)
    if (fieldErrors.value.currentPassword === 'validation.not_allowed')
      fieldErrors.value.currentPassword = 'account.wrongPassword'
    if (Object.keys(fieldErrors.value).length === 0) errorKey.value = errorMessageKey(error)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="card stack" data-test="change-password">
    <div class="row">
      <strong class="spacer">{{ t('account.password') }}</strong>
      <button type="button" class="btn" data-test="change-password-open" @click="toggle">
        {{ open ? t('admin.cancel') : t('account.changePassword') }}
      </button>
    </div>
    <p v-if="saved" class="banner banner-ok" role="status" data-test="password-saved">
      {{ t('account.passwordSaved') }}
    </p>
    <form v-if="open" class="stack" novalidate @submit.prevent="save">
      <div v-if="needsCurrent" class="field">
        <label for="current-password">{{ t('account.currentPassword') }}</label>
        <input
          id="current-password"
          v-model="form.current"
          class="input"
          type="password"
          dir="ltr"
          autocomplete="current-password"
          data-test="current-password"
        />
        <p v-if="fieldErrors.currentPassword" class="error-text small">
          {{ t(fieldErrors.currentPassword) }}
        </p>
      </div>
      <div class="field">
        <label for="next-password" class="with-tip">{{ t('account.newPassword') }}<InfoTip :text="t('signUp.passwordHint')" /></label>
        <input
          id="next-password"
          v-model="form.next"
          class="input"
          type="password"
          dir="ltr"
          autocomplete="new-password"
          data-test="new-password"
        />
        <p v-if="fieldErrors.newPassword" class="error-text small">
          {{ t(fieldErrors.newPassword) }}
        </p>
      </div>
      <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
      <div>
        <button class="btn btn-primary" type="submit" :disabled="busy" data-test="save-password">
          {{ t('account.savePassword') }}
        </button>
      </div>
    </form>
  </div>
</template>
