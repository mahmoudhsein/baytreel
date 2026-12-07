<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  addAgencyUser,
  getAgencyUsers,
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
 * A platform admin's list of one agency's users (architecture §4.2): add someone by email, rename,
 * remove, and set how many users the agency may have. Agencies have one role and no team page, so
 * this is the only place users are managed. Every change is in the agency's audit log.
 */
const props = defineProps<{ agencyId: string; agencyName: string }>()
const emit = defineEmits<{ close: []; changed: [count: number, maxUsers: number | null] }>()
const { t, locale } = useI18n()

const data = ref<AgencyUsers | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const notice = ref<string | null>(null)

const form = reactive({ email: '', displayName: '' })
const formErrors = ref<Record<string, string>>({})
const adding = ref(false)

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

async function add() {
  adding.value = true
  formErrors.value = {}
  errorKey.value = null
  notice.value = null
  try {
    const name = form.displayName.trim()
    const added = await addAgencyUser(props.agencyId, {
      email: form.email.trim(),
      ...(name ? { displayName: name } : {}),
    })
    notice.value = t('admin.users.added', { email: added.email ?? '' })
    form.email = ''
    form.displayName = ''
    await load()
  } catch (error) {
    formErrors.value = fieldErrorKeys(error)
    if (Object.keys(formErrors.value).length === 0) errorKey.value = errorMessageKey(error)
  } finally {
    adding.value = false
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
      <p class="count" data-test="users-count"><AppIcon name="users" small />{{ countText }}</p>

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
                v-if="data.users.length > 1 && removingId !== user.id"
                type="button"
                class="btn btn-small btn-ghost"
                :data-test="`remove-${user.id}`"
                @click="removingId = user.id"
              >
                {{ t('admin.users.remove') }}
              </button>
            </div>
          </template>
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
      <form v-else class="stack add" novalidate data-test="add-user" @submit.prevent="add">
        <div class="row wrap fields">
          <div class="field">
            <label for="add-user-email">{{ t('admin.users.email') }}</label>
            <input
              id="add-user-email"
              v-model="form.email"
              class="input"
              type="email"
              dir="ltr"
              autocomplete="off"
              data-test="add-user-email"
            />
            <p v-if="formErrors.email" class="error-text small">{{ t(formErrors.email) }}</p>
          </div>
          <div class="field">
            <label for="add-user-name">{{ t('admin.users.name') }}</label>
            <input
              id="add-user-name"
              v-model="form.displayName"
              class="input"
              maxlength="120"
              data-test="add-user-name"
            />
            <p v-if="formErrors.displayName" class="error-text small">
              {{ t(formErrors.displayName) }}
            </p>
          </div>
        </div>
        <div>
          <button
            type="submit"
            class="btn btn-primary"
            :disabled="adding"
            data-test="add-user-submit"
          >
            <AppIcon name="plus" small />{{ t('admin.users.add') }}
          </button>
        </div>
      </form>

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

.fields {
  gap: 12px;
}

.fields .field {
  flex: 1 1 220px;
}

.limit-input {
  max-inline-size: 120px;
}
</style>
