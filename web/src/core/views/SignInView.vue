<script setup lang="ts">
import { onBeforeUnmount, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import {
  requestOtp,
  signInWithPassword,
  signUp,
  verifyOtp,
  type VerifyOtpResponse,
} from '@/api/auth'
import { ApiError } from '@/api/client'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'
import { SUPPORTED_LOCALES, setLocale } from '@/i18n'

/**
 * Agency users sign in with their email and password, or create their account with the code BaytReel
 * gave their agency (architecture §4.2). BaytReel staff can still sign in with a code sent by email.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

type Step = 'password' | 'signUp' | 'email' | 'code'
const step = ref<Step>(route.query.join === '1' || route.query.code ? 'signUp' : 'password')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const noticeKey = ref<string | null>(null)

const signInForm = reactive({ email: '', password: '' })
const signUpForm = reactive({
  agencyCode: typeof route.query.code === 'string' ? route.query.code : '',
  name: '',
  email: '',
  password: '',
})
const showPassword = ref(false)

// Staff sign-in with an emailed code.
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

function go(next: Step) {
  resetMessages()
  showPassword.value = false
  step.value = next
}

function showError(error: unknown) {
  fieldErrors.value = fieldErrorKeys(error)
  if (Object.keys(fieldErrors.value).length === 0) errorKey.value = errorMessageKey(error)
}

/** Signed in: members of several agencies choose one first, then everyone goes where they were heading. */
async function finish(response: VerifyOtpResponse) {
  auth.signIn(response)
  const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
  const isInternal = redirect.startsWith('/') && !redirect.startsWith('//')
  const target = isInternal ? redirect : '/'
  if (auth.needsAgencyChoice) {
    await router.replace({
      name: 'choose-agency',
      query: target === '/' ? {} : { redirect: target },
    })
  } else {
    await router.replace(target)
  }
}

function required(values: Record<string, string>): boolean {
  const missing: Record<string, string> = {}
  for (const [field, value] of Object.entries(values)) {
    if (!value.trim()) missing[field] = 'validation.required'
  }
  fieldErrors.value = missing
  return Object.keys(missing).length === 0
}

async function submitPassword() {
  resetMessages()
  if (!required({ email: signInForm.email, password: signInForm.password })) return
  busy.value = true
  try {
    await finish(await signInWithPassword(signInForm.email.trim(), signInForm.password))
  } catch (error) {
    showError(error)
    signInForm.password = ''
  } finally {
    busy.value = false
  }
}

async function submitSignUp() {
  resetMessages()
  if (!required({ ...signUpForm })) return
  busy.value = true
  try {
    await finish(
      await signUp({
        agencyCode: signUpForm.agencyCode.trim(),
        name: signUpForm.name.trim(),
        email: signUpForm.email.trim(),
        password: signUpForm.password,
        language: locale.value,
      }),
    )
  } catch (error) {
    // Said from the point of view of the person joining, not of an admin.
    const own: Record<string, string> = {
      email_taken: 'signUp.emailTaken',
      already_member: 'signUp.alreadyMember',
      user_limit_reached: 'signUp.full',
    }
    const code = error instanceof ApiError ? error.errorCode : null
    if (code && own[code]) errorKey.value = own[code]
    else showError(error)
  } finally {
    busy.value = false
  }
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
    showError(error)
    return false
  }
}

async function submitEmail() {
  resetMessages()
  if (!required({ email: emailInput.value })) return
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

      <template v-if="step === 'password'">
        <div class="heading">
          <h1>{{ t('signIn.title') }}</h1>
          <p class="muted">{{ t('signIn.subtitle') }}</p>
        </div>
        <form class="stack" novalidate data-test="sign-in" @submit.prevent="submitPassword">
          <div class="field">
            <label for="email">{{ t('signIn.email') }}</label>
            <input
              id="email"
              v-model="signInForm.email"
              class="input"
              type="email"
              dir="ltr"
              autocomplete="username"
              inputmode="email"
              autocapitalize="none"
              spellcheck="false"
              :placeholder="t('signIn.emailPlaceholder')"
              :aria-invalid="!!fieldErrors.email"
              data-test="email"
            />
            <p v-if="fieldErrors.email" class="error-text">{{ t(fieldErrors.email) }}</p>
          </div>
          <div class="field">
            <label for="password">{{ t('signIn.password') }}</label>
            <div class="password" dir="ltr">
              <input
                id="password"
                v-model="signInForm.password"
                class="input"
                :type="showPassword ? 'text' : 'password'"
                dir="ltr"
                autocomplete="current-password"
                :aria-invalid="!!fieldErrors.password"
                data-test="password"
              />
              <button
                type="button"
                class="btn-link reveal"
                :aria-pressed="showPassword"
                @click="showPassword = !showPassword"
              >
                {{ showPassword ? t('signIn.hide') : t('signIn.show') }}
              </button>
            </div>
            <p v-if="fieldErrors.password" class="error-text">{{ t(fieldErrors.password) }}</p>
            <p class="hint">{{ t('signIn.forgot') }}</p>
          </div>
          <button
            class="btn btn-primary btn-block"
            type="submit"
            :disabled="busy"
            data-test="submit"
          >
            {{ t('signIn.submit') }}
          </button>
        </form>
        <div class="alt">
          <span class="muted">{{ t('signIn.newHere') }}</span>
          <button type="button" class="btn-link" data-test="to-sign-up" @click="go('signUp')">
            {{ t('signIn.createAccount') }}
          </button>
        </div>
      </template>

      <template v-else-if="step === 'signUp'">
        <div class="heading">
          <h1>{{ t('signUp.title') }}</h1>
          <p class="muted">{{ t('signUp.subtitle') }}</p>
        </div>
        <form class="stack" novalidate data-test="sign-up" @submit.prevent="submitSignUp">
          <div class="field">
            <label for="agency-code">{{ t('signUp.agencyCode') }}</label>
            <input
              id="agency-code"
              v-model="signUpForm.agencyCode"
              class="input code"
              dir="ltr"
              autocomplete="off"
              autocapitalize="characters"
              spellcheck="false"
              :placeholder="t('signUp.agencyCodePlaceholder')"
              :aria-invalid="!!fieldErrors.agencyCode"
              data-test="agency-code"
            />
            <p class="hint">{{ t('signUp.agencyCodeHint') }}</p>
            <p v-if="fieldErrors.agencyCode" class="error-text">{{ t(fieldErrors.agencyCode) }}</p>
          </div>
          <div class="field">
            <label for="name">{{ t('signUp.name') }}</label>
            <input
              id="name"
              v-model="signUpForm.name"
              class="input"
              autocomplete="name"
              maxlength="120"
              :aria-invalid="!!fieldErrors.name"
              data-test="name"
            />
            <p v-if="fieldErrors.name" class="error-text">{{ t(fieldErrors.name) }}</p>
          </div>
          <div class="field">
            <label for="new-email">{{ t('signIn.email') }}</label>
            <input
              id="new-email"
              v-model="signUpForm.email"
              class="input"
              type="email"
              dir="ltr"
              autocomplete="username"
              inputmode="email"
              autocapitalize="none"
              spellcheck="false"
              :placeholder="t('signIn.emailPlaceholder')"
              :aria-invalid="!!fieldErrors.email"
              data-test="new-email"
            />
            <p v-if="fieldErrors.email" class="error-text">{{ t(fieldErrors.email) }}</p>
          </div>
          <div class="field">
            <label for="new-password">{{ t('signIn.password') }}</label>
            <div class="password" dir="ltr">
              <input
                id="new-password"
                v-model="signUpForm.password"
                class="input"
                :type="showPassword ? 'text' : 'password'"
                dir="ltr"
                autocomplete="new-password"
                :aria-invalid="!!fieldErrors.password"
                data-test="new-password"
              />
              <button
                type="button"
                class="btn-link reveal"
                :aria-pressed="showPassword"
                @click="showPassword = !showPassword"
              >
                {{ showPassword ? t('signIn.hide') : t('signIn.show') }}
              </button>
            </div>
            <p class="hint">{{ t('signUp.passwordHint') }}</p>
            <p v-if="fieldErrors.password" class="error-text">{{ t(fieldErrors.password) }}</p>
          </div>
          <button
            class="btn btn-primary btn-block"
            type="submit"
            :disabled="busy"
            data-test="create"
          >
            {{ t('signUp.submit') }}
          </button>
        </form>
        <div class="alt">
          <span class="muted">{{ t('signUp.haveAccount') }}</span>
          <button type="button" class="btn-link" data-test="to-sign-in" @click="go('password')">
            {{ t('signIn.submit') }}
          </button>
        </div>
      </template>

      <template v-else-if="step === 'email'">
        <div class="heading">
          <h1>{{ t('signIn.staffTitle') }}</h1>
          <p class="muted">{{ t('signIn.staffSubtitle') }}</p>
        </div>
        <form class="stack" novalidate @submit.prevent="submitEmail">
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
          <button class="btn btn-primary btn-block" type="submit" :disabled="busy" data-test="send">
            {{ t('signIn.sendCode') }}
          </button>
        </form>
        <div class="alt">
          <button type="button" class="btn-link" @click="go('password')">
            {{ t('signIn.backToPassword') }}
          </button>
        </div>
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
            <button type="button" class="btn-link" :disabled="busy" @click="go('email')">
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
      <button
        v-if="step === 'password'"
        type="button"
        class="btn-link staff"
        data-test="to-staff"
        @click="go('email')"
      >
        {{ t('signIn.staffLink') }}
      </button>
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

.password {
  position: relative;
}

.password .input {
  padding-inline-end: 64px;
}

.reveal {
  position: absolute;
  inset-block: 0;
  inset-inline-end: 12px;
  font-size: 13px;
}

/* Agency codes read left to right in both languages. */
.code {
  font-weight: 600;
  letter-spacing: 0.08em;
  text-transform: uppercase;
}

.alt {
  display: flex;
  justify-content: center;
  gap: 6px;
  flex-wrap: wrap;
}

.staff {
  align-self: center;
  font-size: 13px;
  color: var(--muted);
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
