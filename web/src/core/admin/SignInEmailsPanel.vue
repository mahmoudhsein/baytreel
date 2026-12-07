<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { listUsersWithoutEmail, setUserEmail, type UserWithoutEmail } from '@/api/admin'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { formatDateTime } from '@/core/format'

/**
 * People added while BaytReel signed in by phone have no sign-in email until an admin gives them one.
 * Shown above the agencies only while someone is waiting; once everyone has an email it disappears.
 */
const { t, locale } = useI18n()
const users = ref<UserWithoutEmail[]>([])
const emails = ref<Record<string, string>>({})
const errors = ref<Record<string, string>>({})
const busyId = ref<string | null>(null)
const loadErrorKey = ref<string | null>(null)
const savedCount = ref(0)

async function load() {
  try {
    users.value = await listUsersWithoutEmail()
  } catch (error) {
    loadErrorKey.value = errorMessageKey(error)
  }
}

onMounted(load)

async function save(user: UserWithoutEmail) {
  const email = (emails.value[user.id] ?? '').trim()
  if (!email) {
    errors.value = { ...errors.value, [user.id]: 'validation.required' }
    return
  }
  busyId.value = user.id
  errors.value = { ...errors.value, [user.id]: '' }
  try {
    await setUserEmail(user.id, email)
    users.value = users.value.filter((u) => u.id !== user.id)
    savedCount.value++
  } catch (error) {
    errors.value = {
      ...errors.value,
      [user.id]: fieldErrorKeys(error).email ?? errorMessageKey(error),
    }
  } finally {
    busyId.value = null
  }
}
</script>

<template>
  <section
    v-if="users.length > 0 || savedCount > 0 || loadErrorKey"
    class="card stack"
    data-test="sign-in-emails"
  >
    <div>
      <h2 class="title">{{ t('admin.signInEmails.title') }}</h2>
      <p class="hint">{{ t('admin.signInEmails.hint') }}</p>
    </div>
    <p v-if="loadErrorKey" class="banner banner-bad" role="alert">{{ t(loadErrorKey) }}</p>
    <p v-if="savedCount > 0" class="banner banner-ok" role="status">
      {{ users.length === 0 ? t('admin.signInEmails.allDone') : t('admin.signInEmails.saved') }}
    </p>
    <ul class="people">
      <li v-for="user in users" :key="user.id" class="person" :data-test="`user-${user.id}`">
        <div class="who">
          <strong>{{ user.name ?? t('admin.signInEmails.noName') }}</strong>
          <span v-if="user.phoneNumber" class="muted small"
            ><bdi dir="ltr">{{ user.phoneNumber }}</bdi></span
          >
          <span class="muted small">
            {{
              user.agencies.length
                ? user.agencies
                    .map((a) => `${a.name} (${t(`roles.${a.role}`)})`)
                    .join(locale === 'ar' ? '، ' : ', ')
                : t('admin.signInEmails.noAgency')
            }}
          </span>
          <span class="muted small">
            {{
              user.lastSignInAt
                ? t('admin.signInEmails.lastSignIn', {
                    at: formatDateTime(user.lastSignInAt, locale),
                  })
                : t('admin.signInEmails.neverSignedIn')
            }}
          </span>
        </div>
        <form class="set" novalidate @submit.prevent="save(user)">
          <label class="visually-hidden" :for="`email-${user.id}`">{{
            t('admin.signInEmails.email')
          }}</label>
          <input
            :id="`email-${user.id}`"
            v-model="emails[user.id]"
            class="input"
            type="email"
            dir="ltr"
            autocapitalize="none"
            spellcheck="false"
            :placeholder="t('admin.signInEmails.email')"
            :aria-invalid="!!errors[user.id]"
            data-test="email"
          />
          <button
            class="btn btn-primary"
            type="submit"
            :disabled="busyId === user.id"
            data-test="save"
          >
            {{ t('admin.signInEmails.save') }}
          </button>
          <p v-if="errors[user.id]" class="error-text">{{ t(errors[user.id]!) }}</p>
        </form>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.title {
  margin: 0;
  font-size: 17px;
}

.people {
  display: grid;
  gap: 12px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.person {
  display: grid;
  gap: 8px;
  padding-block-start: 12px;
  border-block-start: 1px solid var(--line2);
}

.who {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.set {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}

.set .input {
  flex: 1 1 220px;
}

.set .error-text {
  flex-basis: 100%;
  margin: 0;
}

@media (min-width: 820px) {
  .person {
    grid-template-columns: 1fr minmax(320px, 1fr);
    align-items: start;
  }
}
</style>
