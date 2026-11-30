<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { requestOtp, verifyOtp } from '@/api/auth'
import { ApiError } from '@/api/client'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

const step = ref<'phone' | 'code'>('phone')
const phoneInput = ref('')
const phoneNumber = ref('')
const code = ref('')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const phoneErrorKey = ref<string | null>(null)
const noticeKey = ref<string | null>(null)

const resendSeconds = ref(0)
let countdown: ReturnType<typeof setInterval> | undefined

function startCountdown(seconds: number) {
  clearInterval(countdown)
  resendSeconds.value = seconds
  countdown = setInterval(() => {
    resendSeconds.value = Math.max(0, resendSeconds.value - 1)
    if (resendSeconds.value === 0) clearInterval(countdown)
  }, 1000)
}

onBeforeUnmount(() => clearInterval(countdown))

function resetMessages() {
  errorKey.value = null
  phoneErrorKey.value = null
  noticeKey.value = null
}

async function sendCode(target: string): Promise<boolean> {
  try {
    const result = await requestOtp(target, locale.value)
    phoneNumber.value = result.phoneNumber
    startCountdown(result.resendAfterSeconds)
    return true
  } catch (error) {
    // A code was sent moments ago: let the user enter it instead of failing.
    if (error instanceof ApiError && error.errorCode === 'otp_too_soon') {
      phoneNumber.value ||= target
      startCountdown(error.retryAfterSeconds ?? 60)
      return true
    }
    phoneErrorKey.value = fieldErrorKeys(error).phoneNumber ?? null
    if (!phoneErrorKey.value) errorKey.value = errorMessageKey(error)
    return false
  }
}

async function submitPhone() {
  resetMessages()
  if (!phoneInput.value.trim()) {
    phoneErrorKey.value = 'validation.required'
    return
  }
  busy.value = true
  phoneNumber.value = ''
  if (await sendCode(phoneInput.value.trim())) {
    code.value = ''
    step.value = 'code'
  }
  busy.value = false
}

async function resend() {
  resetMessages()
  busy.value = true
  if (await sendCode(phoneNumber.value)) {
    code.value = ''
    noticeKey.value = 'signIn.codeResent'
  }
  busy.value = false
}

async function submitCode() {
  if (busy.value || code.value.length !== 6) return
  resetMessages()
  busy.value = true
  try {
    auth.signIn(await verifyOtp(phoneNumber.value, code.value))
    const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
    const isInternal = redirect.startsWith('/') && !redirect.startsWith('//')
    await router.replace(isInternal ? redirect : '/')
  } catch (error) {
    errorKey.value = errorMessageKey(error)
    code.value = ''
  } finally {
    busy.value = false
  }
}

function changeNumber() {
  resetMessages()
  step.value = 'phone'
}

// Codes pasted or auto-filled from WhatsApp submit on their own.
watch(code, (value) => {
  const digits = value.replace(/\D/g, '').slice(0, 6)
  if (digits !== value) code.value = digits
  else if (digits.length === 6) void submitCode()
})
</script>

<template>
  <section class="sign-in stack card">
    <h1>{{ t('signIn.title') }}</h1>

    <form v-if="step === 'phone'" class="stack" novalidate @submit.prevent="submitPhone">
      <div class="field">
        <label for="phone">{{ t('signIn.phone') }}</label>
        <input
          id="phone"
          v-model="phoneInput"
          class="input"
          type="tel"
          dir="ltr"
          autocomplete="tel"
          inputmode="tel"
          :placeholder="t('signIn.phonePlaceholder')"
          :aria-invalid="!!phoneErrorKey"
          data-test="phone"
        />
        <p class="hint">{{ t('signIn.phoneHint') }}</p>
        <p v-if="phoneErrorKey" class="error-text">{{ t(phoneErrorKey) }}</p>
      </div>
      <button class="btn btn-primary btn-block" type="submit" :disabled="busy" data-test="send">
        {{ t('signIn.sendCode') }}
      </button>
    </form>

    <form v-else class="stack" novalidate @submit.prevent="submitCode">
      <p class="muted">
        {{ t('signIn.codeSentTo') }} <bdi dir="ltr">{{ phoneNumber }}</bdi>
      </p>
      <div class="field">
        <label for="code">{{ t('signIn.code') }}</label>
        <input
          id="code"
          v-model="code"
          class="input"
          dir="ltr"
          autocomplete="one-time-code"
          inputmode="numeric"
          maxlength="6"
          data-test="code"
        />
      </div>
      <button
        class="btn btn-primary btn-block"
        type="submit"
        :disabled="busy || code.length !== 6"
        data-test="verify"
      >
        {{ t('signIn.verify') }}
      </button>
      <div class="actions">
        <button
          type="button"
          class="btn-link"
          :disabled="busy || resendSeconds > 0"
          @click="resend"
        >
          {{
            resendSeconds > 0
              ? t('signIn.resendIn', { seconds: resendSeconds })
              : t('signIn.resend')
          }}
        </button>
        <button type="button" class="btn-link" :disabled="busy" @click="changeNumber">
          {{ t('signIn.changeNumber') }}
        </button>
      </div>
    </form>

    <p v-if="noticeKey" class="notice">{{ t(noticeKey) }}</p>
    <p v-if="errorKey" class="error-text" role="alert" data-test="error">{{ t(errorKey) }}</p>
  </section>
</template>

<style scoped>
.sign-in {
  max-width: 26rem;
  margin-inline: auto;
}

.actions {
  display: flex;
  justify-content: space-between;
  gap: 1rem;
  flex-wrap: wrap;
}
</style>
