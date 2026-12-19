<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { requestOtp, verifyOtp, type VerifyOtpResponse } from '@/api/auth'
import { ApiError } from '@/api/client'
import { applyApiError, errorMessageKey } from '@/api/errors'
import InfoTip from '@/core/components/InfoTip.vue'
import { useAuthStore } from '@/core/stores/auth'

/** BaytReel staff sign in here with a 6-digit code sent by email; agency users use the main sign-in page. */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

const step = ref<'email' | 'code'>('email')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const noticeKey = ref<string | null>(null)

const emailInput = ref('')
const email = ref('')
const code = ref('')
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
  fieldErrors.value = {}
  noticeKey.value = null
}

function changeEmail() {
  resetMessages()
  step.value = 'email'
}

async function finish(response: VerifyOtpResponse) {
  auth.signIn(response)
  const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
  const isInternal = redirect.startsWith('/') && !redirect.startsWith('//')
  await router.replace(isInternal ? redirect : '/')
}

async function sendCode(target: string): Promise<boolean> {
  try {
    const result = await requestOtp(target, locale.value)
    email.value = result.email
    startCountdown(result.resendAfterSeconds)
    return true
  } catch (error) {
    // A code was sent moments ago: let them enter it instead of failing.
    if (error instanceof ApiError && error.errorCode === 'otp_too_soon') {
      email.value ||= target
      startCountdown(error.retryAfterSeconds ?? 60)
      return true
    }
    applyApiError(error, fieldErrors, errorKey)
    return false
  }
}

async function submitEmail() {
  resetMessages()
  if (!emailInput.value.trim()) {
    fieldErrors.value = { email: 'validation.required' }
    return
  }
  busy.value = true
  email.value = ''
  if (await sendCode(emailInput.value.trim())) {
    code.value = ''
    step.value = 'code'
  }
  busy.value = false
}

async function resend() {
  resetMessages()
  busy.value = true
  if (await sendCode(email.value)) {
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
    await finish(await verifyOtp(email.value, code.value))
  } catch (error) {
    errorKey.value = errorMessageKey(error)
    code.value = ''
  } finally {
    busy.value = false
  }
}

// Codes pasted or auto-filled from the email submit on their own.
watch(code, (value) => {
  const digits = value.replace(/\D/g, '').slice(0, 6)
  if (digits !== value) code.value = digits
  else if (digits.length === 6) void submitCode()
})
</script>

<template>
  <div class="auth">
    <section class="box">
      <p class="brand"><span class="brand-mark" aria-hidden="true">B</span>{{ t('app.name') }}</p>

      <template v-if="step === 'email'">
        <div class="heading">
          <h1>{{ t('signIn.staffTitle') }}</h1>
        </div>
        <form class="stack" novalidate data-test="staff-form" @submit.prevent="submitEmail">
          <div class="field">
            <label for="staff-email">{{ t('signIn.email') }}</label>
            <input
              id="staff-email"
              v-model="emailInput"
              class="input"
              type="email"
              dir="ltr"
              autocomplete="email"
              inputmode="email"
              autocapitalize="none"
              spellcheck="false"
              :aria-invalid="!!fieldErrors.email"
              data-test="staff-email"
            />
            <p v-if="fieldErrors.email" class="error-text">{{ t(fieldErrors.email) }}</p>
          </div>
          <button class="btn btn-primary btn-wide" type="submit" :disabled="busy" data-test="send">
            {{ t('signIn.sendCode') }}
          </button>
        </form>
      </template>

      <template v-else>
        <div class="heading">
          <h1>{{ t('signIn.codeTitle') }}</h1>
          <p class="muted">
            {{ t('signIn.codeSentTo') }} <bdi dir="ltr">{{ email }}</bdi>
          </p>
          <InfoTip :text="t('signIn.codeHint')" />
        </div>
        <form class="stack" novalidate @submit.prevent="submitCode">
          <div class="field">
            <label for="code">{{ t('signIn.code') }}</label>
            <input
              id="code"
              v-model="code"
              class="input code-input"
              dir="ltr"
              autocomplete="one-time-code"
              inputmode="numeric"
              maxlength="6"
              data-test="code"
            />
          </div>
          <button
            class="btn btn-primary btn-wide"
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
            <button type="button" class="btn-link" :disabled="busy" @click="changeEmail">
              {{ t('signIn.changeEmail') }}
            </button>
          </div>
        </form>
      </template>

      <p v-if="noticeKey" class="notice">{{ t(noticeKey) }}</p>
      <p v-if="errorKey" class="banner banner-bad" role="alert" data-test="error">
        {{ t(errorKey) }}
      </p>
    </section>
  </div>
</template>

<style scoped>
.auth {
  display: grid;
  place-items: center;
  min-height: 100vh;
  padding: 24px 16px;
  background: var(--bg);
}

.box {
  display: flex;
  flex-direction: column;
  gap: 16px;
  width: 100%;
  max-width: 400px;
  padding: 24px;
  border-radius: var(--radius);
  background: var(--card);
  box-shadow: var(--shadow-card);
}

.brand {
  margin: 0;
  font-size: 20px;
}

.brand-mark {
  inline-size: 32px;
  block-size: 32px;
  border-radius: 9px;
}

.heading {
  display: grid;
  gap: 4px;
}

.heading h1 {
  font-size: 26px;
  letter-spacing: -0.02em;
  line-height: 1.15;
}

.heading p {
  margin: 0;
}

/* Codes read left to right in both languages. */
.code-input {
  font-size: 22px;
  font-weight: 600;
  letter-spacing: 0.4em;
  text-align: center;
}

.actions {
  display: flex;
  justify-content: space-between;
  gap: 1rem;
  flex-wrap: wrap;
}
</style>
