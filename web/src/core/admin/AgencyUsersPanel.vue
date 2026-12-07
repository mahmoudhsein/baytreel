<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  getAgencyUsers,
  newAgencyCode,
  resetUserPassword,
  removeAgencyUser,
  renameAgencyUser,
  setUserLimit,
  type AgencyUser,
  type AgencyUsers,
} from '@/api/admin'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatNumber } from '@/core/format'

/**
 * A platform admin's view of one agency's users (architecture §4.2). People join by creating their
 * account with the agency's code, shown here to pass on (and replaced if it leaks). The admin sets how
 * many users the agency may have, renames and removes users (freeing their place) and gives a temporary
 * password to someone who forgot theirs. Every change is in the agency's audit log.
 */
const props = defineProps<{ agencyId: string; agencyName: string; code: string | null }>()
const emit = defineEmits<{
  close: []
  changed: [count: number, maxUsers: number | null]
  code: [code: string]
}>()
const { t, locale } = useI18n()

const data = ref<AgencyUsers | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const notice = ref<string | null>(null)

const confirmingCode = ref(false)
const codeBusy = ref(false)
const copied = ref(false)
/** The temporary password just given, shown once next to its person. */
const temporary = ref<{ id: string; password: string } | null>(null)
const resettingId = ref<string | null>(null)

const limitInput = ref('')
const limitError = ref<string | null>(null)
const savingLimit = ref(false)

const renamingId = ref<string | null>(null)
const renameValue = ref('')
const removingId = ref<string | null>(null)
const busyId = ref<string | null>(null)

const full = computed(
  () =>
    !!data.value && data.value.maxUsers !== null && data.value.users.length >= data.value.maxUsers,
)

const countText = computed(() => {
  if (!data.value) return ''
  const count = data.value.users.length
  const n = formatNumber(count, locale.value)
  return data.value.maxUsers === null
    ? t('admin.users.count', { n }, count)
    : t('admin.users.countOf', { n, max: formatNumber(data.value.maxUsers, locale.value) })
})

function show(next: AgencyUsers) {
  data.value = next
  limitInput.value = next.maxUsers === null ? '' : String(next.maxUsers)
  emit('changed', next.users.length, next.maxUsers)
}

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    show(await getAgencyUsers(props.agencyId))
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

watch(() => props.agencyId, load, { immediate: true })

async function copyCode() {
  if (!props.code) return
  try {
    await navigator.clipboard.writeText(props.code)
    copied.value = true
  } catch {
    // Copying is a help; the code is on screen.
  }
}

async function replaceCode() {
  codeBusy.value = true
  errorKey.value = null
  try {
    emit('code', (await newAgencyCode(props.agencyId)).signUpCode)
    confirmingCode.value = false
    copied.value = false
    notice.value = t('admin.users.codeReplaced')
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    codeBusy.value = false
  }
}

async function resetPassword(user: AgencyUser) {
  busyId.value = user.id
  errorKey.value = null
  try {
    const { temporaryPassword } = await resetUserPassword(props.agencyId, user.id)
    temporary.value = { id: user.id, password: temporaryPassword }
    resettingId.value = null
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    busyId.value = null
  }
}

async function saveLimit() {
  savingLimit.value = true
  limitError.value = null
  notice.value = null
  try {
    const raw = limitInput.value.toString().trim()
    show(await setUserLimit(props.agencyId, raw === '' ? null : Number(raw)))
    notice.value = t('admin.users.limitSaved')
  } catch (error) {
    limitError.value = fieldErrorKeys(error).maxUsers ?? errorMessageKey(error)
  } finally {
    savingLimit.value = false
  }
}

function startRename(user: AgencyUser) {
  renamingId.value = user.id
  renameValue.value = user.displayName ?? ''
  removingId.value = null
}

function stopRename() {
  renamingId.value = null
}

async function rename(user: AgencyUser) {
  busyId.value = user.id
  errorKey.value = null
  try {
    await renameAgencyUser(props.agencyId, user.id, renameValue.value.trim())
    renamingId.value = null
    await load()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    busyId.value = null
  }
}

async function remove(user: AgencyUser) {
  busyId.value = user.id
  errorKey.value = null
  try {
    await removeAgencyUser(props.agencyId, user.id)
    removingId.value = null
    await load()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    busyId.value = null
  }
}
</script>

<template>
  <section class="card stack panel" data-test="agency-users">
    <div class="row">
      <h2 class="spacer">{{ t('admin.users.title', { agency: agencyName }) }}</h2>
      <button type="button" class="btn btn-small btn-ghost" @click="emit('close')">
        {{ t('admin.cancel') }}
      </button>
    </div>
    <p class="muted small">{{ t('admin.users.intro') }}</p>
    <p v-if="loading && !data" class="muted">{{ t('admin.loading') }}</p>
    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-if="notice" class="banner banner-ok" role="status" data-test="users-notice">
      {{ notice }}
    </p>

    <template v-if="data">
      <div class="code-box" data-test="agency-code">
        <span class="muted small">{{ t('admin.users.code') }}</span>
        <div class="row wrap">
          <bdi dir="ltr" class="code" data-test="agency-code-value">{{ code ?? '—' }}</bdi>
          <button v-if="code" type="button" class="btn btn-small" @click="copyCode">
            {{ copied ? t('admin.users.copied') : t('admin.users.copy') }}
          </button>
          <button
            v-if="!confirmingCode"
            type="button"
            class="btn btn-small btn-ghost"
            data-test="new-code"
            @click="confirmingCode = true"
          >
            {{ t('admin.users.newCode') }}
          </button>
        </div>
        <p class="muted small">{{ t('admin.users.codeHint') }}</p>
        <div v-if="confirmingCode" class="confirm row wrap" role="group">
          <span class="small">{{ t('admin.users.newCodeConfirm') }}</span>
          <button
            type="button"
            class="btn btn-small btn-danger"
            :disabled="codeBusy"
            data-test="new-code-confirm"
            @click="replaceCode"
          >
            {{ t('admin.users.newCode') }}
          </button>
          <button type="button" class="btn btn-small btn-ghost" @click="confirmingCode = false">
            {{ t('admin.cancel') }}
          </button>
        </div>
      </div>

      <p class="count" data-test="users-count"><AppIcon name="users" small />{{ countText }}</p>
      <p v-if="data.users.length === 0" class="muted" data-test="users-empty">
        {{ t('admin.users.empty') }}
      </p>

      <ul class="users" data-test="users-list">
        <li v-for="user in data.users" :key="user.id" class="user" :data-test="`user-${user.id}`">
          <template v-if="renamingId === user.id">
            <input
              v-model="renameValue"
              class="input"
              maxlength="120"
              :aria-label="t('admin.users.name')"
              data-test="rename-input"
            />
            <div class="row wrap">
              <button
                type="button"
                class="btn btn-small btn-primary"
                :disabled="busyId === user.id"
                data-test="rename-save"
                @click="rename(user)"
              >
                {{ t('admin.users.save') }}
              </button>
              <button type="button" class="btn btn-small btn-ghost" @click="stopRename">
                {{ t('admin.cancel') }}
              </button>
            </div>
          </template>
          <template v-else>
            <span class="who">
              <strong>{{ user.displayName ?? t('admin.users.noName') }}</strong>
              <bdi v-if="user.email" dir="ltr" class="muted small">{{ user.email }}</bdi>
            </span>
            <div class="row wrap actions">
              <button
                type="button"
                class="btn btn-small btn-ghost"
                :data-test="`rename-${user.id}`"
                @click="startRename(user)"
              >
                {{ t('admin.users.rename') }}
              </button>
              <button
                type="button"
                class="btn btn-small btn-ghost"
                :data-test="`reset-${user.id}`"
                @click="resettingId = user.id"
              >
                {{ t('admin.users.resetPassword') }}
              </button>
              <button
                v-if="removingId !== user.id"
                type="button"
                class="btn btn-small btn-ghost"
                :data-test="`remove-${user.id}`"
                @click="removingId = user.id"
              >
                {{ t('admin.users.remove') }}
              </button>
            </div>
          </template>
          <div v-if="resettingId === user.id" class="confirm row wrap" role="group">
            <span class="small">{{ t('admin.users.resetConfirm') }}</span>
            <button
              type="button"
              class="btn btn-small btn-primary"
              :disabled="busyId === user.id"
              :data-test="`reset-confirm-${user.id}`"
              @click="resetPassword(user)"
            >
              {{ t('admin.users.resetPassword') }}
            </button>
            <button type="button" class="btn btn-small btn-ghost" @click="resettingId = null">
              {{ t('admin.cancel') }}
            </button>
          </div>
          <div
            v-if="temporary?.id === user.id"
            class="confirm temporary"
            role="status"
            data-test="temporary-password"
          >
            <span class="small">{{ t('admin.users.temporary') }}</span>
            <bdi dir="ltr" class="code">{{ temporary.password }}</bdi>
          </div>
          <div v-if="removingId === user.id" class="confirm row wrap" role="group">
            <span class="small">{{
              t('admin.users.removeConfirm', {
                name: user.displayName ?? user.email ?? t('admin.users.noName'),
              })
            }}</span>
            <button
              type="button"
              class="btn btn-small btn-danger"
              :disabled="busyId === user.id"
              :data-test="`remove-confirm-${user.id}`"
              @click="remove(user)"
            >
              {{ t('admin.users.remove') }}
            </button>
            <button type="button" class="btn btn-small btn-ghost" @click="removingId = null">
              {{ t('admin.cancel') }}
            </button>
          </div>
        </li>
      </ul>

      <p v-if="full" class="banner banner-sea small" data-test="users-full">
        {{ t('admin.users.full') }}
      </p>

      <form class="stack limit" novalidate data-test="user-limit" @submit.prevent="saveLimit">
        <div class="field">
          <label for="user-limit">{{ t('admin.users.limit') }}</label>
          <div class="row wrap">
            <input
              id="user-limit"
              v-model="limitInput"
              class="input limit-input"
              type="number"
              min="1"
              inputmode="numeric"
              dir="ltr"
              data-test="user-limit-input"
            />
            <button
              type="submit"
              class="btn btn-small"
              :disabled="savingLimit"
              data-test="user-limit-save"
            >
              {{ t('admin.users.saveLimit') }}
            </button>
          </div>
          <p class="muted small">{{ t('admin.users.limitHint') }}</p>
          <p v-if="limitError" class="error-text small" role="alert">{{ t(limitError) }}</p>
        </div>
      </form>
    </template>
  </section>
</template>

<style scoped>
.count {
  display: flex;
  align-items: center;
  gap: 6px;
  margin: 0;
  font-weight: 600;
}

.users {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.user {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 12px;
  padding: 10px 12px;
  border-radius: 12px;
  background: var(--bg);
}

.who {
  display: flex;
  flex-direction: column;
  flex: 1 1 200px;
  min-width: 0;
}

.who bdi {
  overflow-wrap: anywhere;
}

.confirm {
  flex-basis: 100%;
  gap: 8px;
  align-items: center;
}

.code-box {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 12px;
  border-radius: 12px;
  border: 1px dashed var(--line);
}

.code-box p {
  margin: 0;
}

.code {
  font-size: 18px;
  font-weight: 700;
  letter-spacing: 0.08em;
}

.temporary {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 2px;
}

.limit-input {
  max-inline-size: 120px;
}
</style>
