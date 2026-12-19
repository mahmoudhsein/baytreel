<script setup lang="ts">
import AppIcon from '@/core/components/AppIcon.vue'
import { reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { signInWithPassword, signUp, type VerifyOtpResponse } from '@/api/auth'
import { ApiError } from '@/api/client'
import { applyApiError } from '@/api/errors'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Agency users sign in with their email and password, or create their account with the code BaytReel
 * gave their agency (architecture §4.2). BaytReel staff sign in on their own page (`StaffSignInView`).
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

type Step = 'password' | 'signUp'
const step = ref<Step>(route.query.join === '1' || route.query.code ? 'signUp' : 'password')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})

const signInForm = reactive({ email: '', password: '' })
const signUpForm = reactive({
  agencyCode: typeof route.query.code === 'string' ? route.query.code : '',
  name: '',
  email: '',
  password: '',
})
const showPassword = ref(false)

function resetMessages() {
  errorKey.value = null
  fieldErrors.value = {}
}

function go(next: Step) {
  resetMessages()
  showPassword.value = false
  step.value = next
}

function showError(error: unknown) {
  applyApiError(error, fieldErrors, errorKey)
}

/** Signed in: everyone goes where they were heading, into their own agency. */
async function finish(response: VerifyOtpResponse) {
  auth.signIn(response)
  const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
  const isInternal = redirect.startsWith('/') && !redirect.startsWith('//')
  const target = isInternal ? redirect : '/'
  await router.replace(target)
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
      belongs_to_another_agency: 'signUp.otherAgency',
      user_limit_reached: 'signUp.full',
    }
    const code = error instanceof ApiError ? error.errorCode : null
    if (code && own[code]) errorKey.value = own[code]
    else showError(error)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="auth">
    <aside class="panel">
      <p class="panel-brand">
        <span class="panel-mark" aria-hidden="true">B</span>{{ t('app.name') }}
      </p>
      <div class="panel-body">
        <h2>{{ t('signIn.panelTitle') }}</h2>
        <ul>
          <li>
            <AppIcon name="check" /><span><b>Fix</b> · {{ t('signIn.panelFix') }}</span>
          </li>
          <li>
            <AppIcon name="sparkle" /><span><b>Studio</b> · {{ t('signIn.panelStudio') }}</span>
          </li>
          <li>
            <AppIcon name="chat" /><span><b>Assistant</b> · {{ t('signIn.panelAssistant') }}</span>
          </li>
        </ul>
      </div>
      <p class="panel-note">{{ t('signIn.panelNote') }}</p>
    </aside>

    <section class="box">
      <p class="brand brand-small">
        <span class="brand-mark" aria-hidden="true">B</span>{{ t('app.name') }}
      </p>

      <div class="tabs tabs-segmented" role="tablist">
        <button
          type="button"
          role="tab"
          class="tab"
          :aria-selected="step === 'password'"
          data-test="to-sign-in"
          @click="go('password')"
        >
          {{ t('signIn.submit') }}
        </button>
        <button
          type="button"
          role="tab"
          class="tab"
          :aria-selected="step === 'signUp'"
          data-test="to-sign-up"
          @click="go('signUp')"
        >
          {{ t('signIn.createAccount') }}
        </button>
      </div>

      <template v-if="step === 'password'">
        <div class="heading">
          <h1>{{ t('signIn.title') }}</h1>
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
                class="icon-btn reveal"
                :aria-label="showPassword ? t('signIn.hide') : t('signIn.show')"
                :aria-pressed="showPassword"
                @click="showPassword = !showPassword"
              >
                <AppIcon :name="showPassword ? 'eyeOff' : 'eye'" />
              </button>
            </div>
            <p v-if="fieldErrors.password" class="error-text">{{ t(fieldErrors.password) }}</p>
          </div>
          <button
            class="btn btn-primary btn-wide"
            type="submit"
            :disabled="busy"
            data-test="submit"
          >
            {{ t('signIn.submit') }}
          </button>
        </form>
      </template>

      <template v-else>
        <div class="heading">
          <h1>{{ t('signUp.title') }}</h1>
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
              :aria-invalid="!!fieldErrors.agencyCode"
              data-test="agency-code"
            />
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
                class="icon-btn reveal"
                :aria-label="showPassword ? t('signIn.hide') : t('signIn.show')"
                :aria-pressed="showPassword"
                @click="showPassword = !showPassword"
              >
                <AppIcon :name="showPassword ? 'eyeOff' : 'eye'" />
              </button>
            </div>
            <p v-if="fieldErrors.password" class="error-text">{{ t(fieldErrors.password) }}</p>
          </div>
          <button
            class="btn btn-primary btn-wide"
            type="submit"
            :disabled="busy"
            data-test="create"
          >
            {{ t('signUp.submit') }}
          </button>
        </form>
      </template>

      <p v-if="errorKey" class="banner banner-bad" role="alert" data-test="error">
        {{ t(errorKey) }}
      </p>
    </section>
  </div>
</template>

<style scoped>
.auth {
  display: grid;
  min-height: 100vh;
  background: var(--bg);
}

.panel {
  display: none;
}

.box {
  display: flex;
  flex-direction: column;
  gap: 20px;
  inline-size: 100%;
  max-inline-size: 440px;
  /* Top-aligned, so the tabs keep their place when the form below gets shorter or longer. */
  margin: 0 auto auto;
  padding: clamp(32px, 12vh, 120px) 20px 32px;
}

.brand-small {
  margin: 0;
  font-size: 20px;
}

.brand-small .brand-mark {
  inline-size: 32px;
  block-size: 32px;
  border-radius: 9px;
}

.heading {
  display: grid;
  gap: 4px;
}

.heading h1 {
  font-size: 28px;
  letter-spacing: -0.02em;
  line-height: 1.15;
}

.heading p {
  margin: 0;
}

.password {
  position: relative;
}

.password .input {
  padding-inline-end: 52px;
}

.reveal {
  position: absolute;
  inset-block: 0;
  inset-inline-end: 4px;
  margin: auto 0;
  inline-size: 36px;
  block-size: 36px;
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
}

/* Agency codes read left to right in both languages. */
.code {
  font-weight: 600;
  letter-spacing: 0.08em;
  text-transform: uppercase;
}

/* Wide screens: a dark green panel beside the form; on phones only the form remains. */
@media (min-width: 820px) {
  .auth {
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
  }

  .panel {
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    gap: 32px;
    padding: 56px;
    background: var(--brand-green);
    color: var(--on-brand);
  }

  .brand-small {
    display: none;
  }

  .box {
    padding: 56px 32px;
  }
}

.panel-brand {
  display: flex;
  align-items: center;
  gap: 12px;
  margin: 0;
  font-size: 22px;
  font-weight: 700;
}

.panel-mark {
  display: grid;
  place-items: center;
  inline-size: 44px;
  block-size: 44px;
  border-radius: 12px;
  background: rgb(255 255 255 / 0.14);
  font-size: 20px;
}

.panel-body h2 {
  max-inline-size: 18em;
  margin: 0 0 40px;
  font-size: clamp(28px, 3vw, 40px);
  line-height: 1.2;
  letter-spacing: -0.02em;
}

.panel-body ul {
  display: grid;
  gap: 20px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.panel-body li {
  display: flex;
  align-items: center;
  gap: 14px;
  font-size: 16px;
}

.panel-note {
  margin: 0;
  color: var(--on-brand-soft);
  font-size: 14px;
}
</style>
