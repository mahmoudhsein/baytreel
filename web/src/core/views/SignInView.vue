<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { requestOtp, verifyOtp } from '@/api/auth'
import { ApiError } from '@/api/client'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import { SUPPORTED_LOCALES, setLocale } from '@/i18n'

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

const step = ref<'email' | 'code'>('email')
const emailInput = ref('')
const email = ref('')
const code = ref('')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const emailErrorKey = ref<string | null>(null)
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
  emailErrorKey.value = null
  noticeKey.value = null
}

async function sendCode(target: string): Promise<boolean> {
  try {
    const result = await requestOtp(target, locale.value)
    email.value = result.email
    startCountdown(result.resendAfterSeconds)
    return true
  } catch (error) {
    // A code was sent moments ago: let the user enter it instead of failing.
    if (error instanceof ApiError && error.errorCode === 'otp_too_soon') {
      email.value ||= target
      startCountdown(error.retryAfterSeconds ?? 60)
      return true
    }
    emailErrorKey.value = fieldErrorKeys(error).email ?? null
    if (!emailErrorKey.value) errorKey.value = errorMessageKey(error)
    return false
  }
}

async function submitEmail() {
  resetMessages()
  if (!emailInput.value.trim()) {
    emailErrorKey.value = 'validation.required'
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
    auth.signIn(await verifyOtp(email.value, code.value))
    const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
    const isInternal = redirect.startsWith('/') && !redirect.startsWith('//')
    const target = isInternal ? redirect : '/'
    // Members of several agencies choose one first, then go where they were heading.
    if (auth.needsAgencyChoice) {
      await router.replace({
        name: 'choose-agency',
        query: target === '/' ? {} : { redirect: target },
      })
    } else {
      await router.replace(target)
    }
  } catch (error) {
    errorKey.value = errorMessageKey(error)
    code.value = ''
  } finally {
    busy.value = false
  }
}

function changeEmail() {
  resetMessages()
  step.value = 'email'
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
          <h1>{{ t('signIn.title') }}</h1>
          <p class="muted">{{ t('signIn.subtitle') }}</p>
        </div>
        <form class="stack" novalidate @submit.prevent="submitEmail">
          <div class="field">
            <label for="email">{{ t('signIn.email') }}</label>
            <input
              id="email"
              v-model="emailInput"
              class="input"
              type="email"
              dir="ltr"
              autocomplete="email"
              inputmode="email"
              autocapitalize="none"
              spellcheck="false"
              :placeholder="t('signIn.emailPlaceholder')"
              :aria-invalid="!!emailErrorKey"
              data-test="email"
            />
            <p class="hint">{{ t('signIn.emailHint') }}</p>
            <p v-if="emailErrorKey" class="error-text">{{ t(emailErrorKey) }}</p>
          </div>
          <button class="btn btn-primary btn-block" type="submit" :disabled="busy" data-test="send">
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
          <p class="hint">{{ t('signIn.codeHint') }}</p>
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

      <div class="languages">
        <button
          v-for="lang in SUPPORTED_LOCALES"
          :key="lang"
          type="button"
          class="btn btn-ghost btn-small"
          :lang="lang"
          :aria-pressed="locale === lang"
          @click="setLocale(lang)"
        >
          {{ t(`language.${lang}`) }}
        </button>
      </div>
    </section>
  </div>
</template>

<style scoped>
.auth {
  display: grid;
  place-items: center;
  min-height: 100vh;
  padding: 24px 16px;
  background: linear-gradient(180deg, var(--sea-tint), var(--bg) 60%);
}

.box {
  display: flex;
  flex-direction: column;
  gap: 16px;
  width: 100%;
  max-width: 400px;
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

.languages {
  display: flex;
  justify-content: center;
  gap: 14px;
}

.languages [aria-pressed='true'] {
  color: var(--sea);
  font-weight: 600;
}
</style>
