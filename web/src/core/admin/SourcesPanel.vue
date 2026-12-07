<script setup lang="ts">
import EmptyState from '@/core/components/EmptyState.vue'
import { computed, onMounted, onUnmounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  createSource,
  deleteSource,
  listAgencies,
  listSources,
  FileTooLargeError,
  stopSync,
  syncSource,
  updateSource,
  uploadSourceFile,
  type AdminAgency,
  type AdminSource,
  type SourceKind,
} from '@/api/admin'
import AppIcon from '@/core/components/AppIcon.vue'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { formatDateTime, formatNumber } from '@/core/format'
import { syncReasonText } from './syncReasons'

/** Complete runs are routine; incomplete ones need a look. */
function runBadge(status: string) {
  return status === 'incomplete' ? 'badge-amber' : status === 'running' ? 'badge-sea' : ''
}

const { t, te, locale } = useI18n()
const sources = ref<AdminSource[]>([])
const agencies = ref<AdminAgency[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)
const syncNotice = ref<string | null>(null)

/** A website is added by its address alone; BaytReel works out how to read it on the first sync. */
const form = reactive({
  agencyId: '',
  kind: 'api' as SourceKind,
  websiteUrl: '',
  apiUrl: '',
  apiKey: '',
  /** Testing only: read just the first N listings on each sync (empty reads all). */
  testLimit: '' as number | '',
  /** A file source's first import file, uploaded right after the source is created. */
  file: null as File | null,
})

/** An empty or zero box means "every listing". */
const limitOf = (value: number | '') => (typeof value === 'number' && value > 0 ? value : null)
const formErrors = ref<Record<string, string>>({})
const saving = ref(false)
const createdNotice = ref<SourceKind | null>(null)
/** The new-source form stays closed until asked for, so the page leads with the sources. */
const creating = ref(false)

function openCreate() {
  createdNotice.value = null
  formErrors.value = {}
  creating.value = true
}
const uploadingId = ref<string | null>(null)
const uploadNotice = ref<string | null>(null)

/** The file chosen in a file input, or null. */
function pickedFile(event: Event): File | null {
  const input = event.target as HTMLInputElement
  return input.files?.[0] ?? null
}

/** Uploads an import file to a file source; nothing syncs until Sync now. */
async function uploadFile(sourceId: string, name: string, file: File) {
  uploadNotice.value = null
  uploadingId.value = sourceId
  try {
    await uploadSourceFile(sourceId, file)
    uploadNotice.value = name
  } finally {
    uploadingId.value = null
  }
}

function fileErrorKey(error: unknown) {
  return error instanceof FileTooLargeError ? 'admin.sources.fileTooLarge' : errorMessageKey(error)
}

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    ;[sources.value, agencies.value] = await Promise.all([listSources(), listAgencies()])
    if (!form.agencyId && agencies.value[0]) form.agencyId = agencies.value[0].id
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

/** Sync now stays off while the server says a sync is queued or running; the list refreshes until it ends. */
const pressed = ref(new Set<string>())
const isSyncing = (row: AdminSource) => !!row.source.syncing || pressed.value.has(row.source.id)
let poll: ReturnType<typeof setTimeout> | undefined

function schedulePoll() {
  clearTimeout(poll)
  if (sources.value.some((row) => row.source.syncing)) poll = setTimeout(refresh, 5000)
}

async function refresh() {
  try {
    sources.value = await listSources()
  } catch {
    // The next press or reload shows the error; polling just stops.
  }
  pressed.value = new Set()
  schedulePoll()
}

onMounted(async () => {
  await load()
  schedulePoll()
})
onUnmounted(() => clearTimeout(poll))

const stoppingId = ref<string | null>(null)

async function stop(row: AdminSource) {
  errorKey.value = null
  stoppingId.value = row.source.id
  try {
    await stopSync(row.source.id)
    await refresh()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    stoppingId.value = null
  }
}

const editingId = ref<string | null>(null)
const editForm = reactive({ name: '', testLimit: '' as number | '', file: null as File | null })
const editErrors = ref<Record<string, string>>({})
const editSaving = ref(false)
const editing = computed(() => sources.value.find((r) => r.source.id === editingId.value) ?? null)

function openEdit(row: AdminSource) {
  deletingId.value = null
  editingId.value = row.source.id
  editForm.name = row.source.name
  editForm.testLimit = row.source.testLimit ?? ''
  editForm.file = null
  editErrors.value = {}
}

async function saveEdit(row: AdminSource) {
  editSaving.value = true
  editErrors.value = {}
  errorKey.value = null
  try {
    await updateSource(row.source.id, {
      name: editForm.name.trim(),
      testLimit: limitOf(editForm.testLimit),
    })
    if (editForm.file) await uploadFile(row.source.id, editForm.name.trim(), editForm.file)
    editingId.value = null
    await refresh()
  } catch (error) {
    editErrors.value = fieldErrorKeys(error)
    if (Object.keys(editErrors.value).length === 0) errorKey.value = fileErrorKey(error)
  } finally {
    editSaving.value = false
  }
}

const deletingId = ref<string | null>(null)
const deleteBusy = ref(false)
const deleting = computed(() => sources.value.find((r) => r.source.id === deletingId.value) ?? null)

function openDelete(row: AdminSource) {
  editingId.value = null
  deletingId.value = row.source.id
}

async function confirmDelete(row: AdminSource) {
  deleteBusy.value = true
  errorKey.value = null
  try {
    await deleteSource(row.source.id)
    deletingId.value = null
    await refresh()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    deleteBusy.value = false
  }
}

/** A file source syncs only once it has a file; uploading alone never syncs. */
const needsFile = (row: AdminSource) => row.source.kind === 'file' && !row.source.fileUploadedAt

async function sync(row: AdminSource) {
  errorKey.value = null
  syncNotice.value = null
  try {
    pressed.value = new Set([...pressed.value, row.source.id])
    await syncSource(row.source.id)
    syncNotice.value = row.source.name
    await refresh()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
    // Already queued or running elsewhere: show the server's state.
    await refresh()
  }
}

async function submit() {
  formErrors.value = {}
  errorKey.value = null
  createdNotice.value = null
  saving.value = true
  try {
    const website = form.kind === 'website'
    const api = form.kind === 'api'
    if (form.kind === 'file' && !form.file) {
      formErrors.value = { file: 'validation.required' }
      return
    }
    const created = await createSource(form.agencyId, {
      kind: form.kind,
      websiteUrl: website ? form.websiteUrl.trim() : undefined,
      apiUrl: api ? form.apiUrl.trim() : undefined,
      apiKey: api && form.apiKey.trim() ? form.apiKey.trim() : undefined,
      testLimit: limitOf(form.testLimit) ?? undefined,
    })
    createdNotice.value = form.kind
    if (form.kind === 'file' && form.file) {
      try {
        await uploadFile(created.id, created.name, form.file)
      } catch (error) {
        // The source exists; its file can be uploaded again from Edit.
        errorKey.value = fileErrorKey(error)
      }
    }
    creating.value = false
    form.websiteUrl = ''
    form.apiUrl = ''
    form.apiKey = ''
    form.testLimit = ''
    form.file = null
    await load()
  } catch (error) {
    formErrors.value = fieldErrorKeys(error)
    if (Object.keys(formErrors.value).length === 0) errorKey.value = errorMessageKey(error)
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <div class="stack">
    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-if="syncNotice" class="banner banner-ok">
      {{ t('admin.sources.syncQueued', { name: syncNotice }) }}
    </p>
    <p v-if="uploadNotice" class="banner banner-ok" data-test="upload-notice">
      {{ t('admin.sources.uploaded', { name: uploadNotice }) }}
    </p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState v-else-if="sources.length === 0" icon="link" :text="t('admin.sources.empty')" />
    <div v-else class="table-wrap card">
      <table class="table stack-on-phone" data-test="sources">
        <thead>
          <tr>
            <th>{{ t('admin.sources.source') }}</th>
            <th>{{ t('admin.sources.health') }}</th>
            <th>{{ t('admin.sources.lastRun') }}</th>
            <th>{{ t('admin.sources.found') }}</th>
            <th>{{ t('admin.sources.failedPages') }}</th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in sources" :key="row.source.id">
            <td class="source-cell">
              <strong>{{ row.source.name }}</strong>
              <div class="muted small">
                {{ row.agencyName }} · {{ t(`admin.sources.kinds.${row.source.kind}`) }}
              </div>
              <div
                v-if="row.source.kind === 'file'"
                class="muted small"
                :data-test="`file-${row.source.id}`"
              >
                <template v-if="row.source.fileUploadedAt">
                  {{
                    row.source.fileName
                      ? t('admin.sources.currentFile')
                      : t('admin.sources.fileUploadedAt')
                  }}:
                  <bdi v-if="row.source.fileName" class="file-name">{{ row.source.fileName }}</bdi>
                  <template v-if="row.source.fileName"> · </template>
                  {{ formatDateTime(row.source.fileUploadedAt, locale) }}
                </template>
                <template v-else>{{ t('admin.sources.noFile') }}</template>
              </div>
              <span
                v-if="row.source.kind === 'website' && !row.source.permissionOnFile"
                class="badge badge-bad"
                >{{ t('admin.sources.noPermission') }}</span
              >
              <span
                v-if="row.source.testLimit"
                class="badge badge-amber"
                :data-test="`limit-${row.source.id}`"
                >{{
                  t('admin.sources.testLimitBadge', {
                    n: formatNumber(row.source.testLimit, locale),
                  })
                }}</span
              >
              <span v-if="!row.source.enabled" class="badge">{{
                t('admin.sources.disabled')
              }}</span>
            </td>
            <td :data-label="t('admin.sources.health')">
              <span :class="['health', row.source.healthy ? 'health-ok' : 'health-bad']">
                {{ row.source.healthy ? t('admin.sources.healthy') : t('admin.sources.unhealthy') }}
              </span>
              <div class="muted small">
                {{ t('admin.sources.lastComplete') }}:
                {{ formatDateTime(row.source.lastCompleteRunAt, locale) }}
              </div>
            </td>
            <td :data-label="t('admin.sources.lastRun')">
              <template v-if="row.source.lastRun">
                <span :class="['badge', runBadge(row.source.lastRun.status)]">{{
                  t(`admin.sources.status.${row.source.lastRun.status}`)
                }}</span>
                <div class="muted small">
                  {{ formatDateTime(row.source.lastRun.startedAt, locale) }}
                </div>
                <span v-if="row.source.lastRun.layoutChanged" class="badge badge-bad">{{
                  t('admin.sources.layoutChanged')
                }}</span>
                <div
                  v-for="reason in row.source.lastRun.incompleteReasons"
                  :key="reason"
                  class="muted small"
                >
                  {{ syncReasonText(reason, t, te) }}
                </div>
              </template>
              <span v-else class="muted">{{ t('admin.sources.never') }}</span>
            </td>
            <td class="num" :data-label="t('admin.sources.found')">
              <template v-if="row.source.lastRun">
                {{ formatNumber(row.source.lastRun.found, locale) }}
                <span v-if="row.source.expectedListings !== null" class="muted">
                  / {{ formatNumber(row.source.expectedListings, locale) }}
                </span>
              </template>
            </td>
            <td class="num" :data-label="t('admin.sources.failedPages')">
              {{ row.source.lastRun ? formatNumber(row.source.lastRun.failedPages, locale) : '' }}
            </td>
            <td class="row-actions">
              <div class="actions">
                <!-- Sync now turns into Stop, in the same place, while the server has a sync queued or running. -->
                <button
                  v-if="row.source.syncing"
                  type="button"
                  class="btn btn-small"
                  :disabled="stoppingId === row.source.id"
                  :data-test="`stop-${row.source.id}`"
                  @click="stop(row)"
                >
                  {{ t('admin.sources.stop') }}
                </button>
                <button
                  v-else
                  type="button"
                  class="btn btn-small"
                  :data-test="`sync-${row.source.id}`"
                  :disabled="needsFile(row) || isSyncing(row)"
                  :title="needsFile(row) ? t('admin.sources.syncNeedsFile') : undefined"
                  @click="sync(row)"
                >
                  <AppIcon name="refresh" small />{{
                    isSyncing(row) ? t('admin.sources.syncing') : t('admin.sources.syncNow')
                  }}
                </button>
                <button
                  type="button"
                  class="btn btn-small"
                  :aria-expanded="editingId === row.source.id"
                  :data-test="`edit-${row.source.id}`"
                  @click="openEdit(row)"
                >
                  {{ t('admin.sources.edit') }}
                </button>
                <button
                  type="button"
                  class="btn btn-small btn-danger"
                  :disabled="isSyncing(row)"
                  :aria-expanded="deletingId === row.source.id"
                  :data-test="`delete-${row.source.id}`"
                  @click="openDelete(row)"
                >
                  {{ t('admin.sources.delete') }}
                </button>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <form
      v-if="editing"
      class="card stack"
      novalidate
      data-test="edit-source"
      @submit.prevent="saveEdit(editing)"
    >
      <h2>{{ t('admin.sources.editTitle', { name: editing.source.name }) }}</h2>
      <div class="form-grid">
        <div class="field">
          <label for="edit-source-name">{{ t('admin.sources.name') }}</label>
          <input
            id="edit-source-name"
            v-model="editForm.name"
            class="input"
            maxlength="120"
            :aria-invalid="!!editErrors.name"
            data-test="edit-source-name"
          />
          <p v-if="editErrors.name" class="error-text">{{ t(editErrors.name) }}</p>
        </div>
        <div class="field">
          <label for="edit-source-limit">{{ t('admin.sources.testLimit') }}</label>
          <input
            id="edit-source-limit"
            v-model.number="editForm.testLimit"
            class="input"
            type="number"
            min="1"
            max="20000"
            inputmode="numeric"
            :placeholder="t('admin.sources.testLimitAll')"
            :aria-invalid="!!editErrors.testLimit"
            data-test="edit-source-limit"
          />
          <p class="hint">{{ t('admin.sources.testLimitHint') }}</p>
          <p v-if="editErrors.testLimit" class="error-text">{{ t(editErrors.testLimit) }}</p>
        </div>
        <div v-if="editing.source.kind === 'file'" class="field">
          <label for="edit-source-file">{{ t('admin.sources.replaceFile') }}</label>
          <input
            id="edit-source-file"
            class="input"
            type="file"
            accept=".jsonl,application/x-ndjson"
            data-test="edit-source-file"
            @change="editForm.file = pickedFile($event)"
          />
          <p class="hint">{{ t('admin.sources.replaceFileHint') }}</p>
        </div>
      </div>
      <div class="row">
        <button class="btn btn-primary" type="submit" :disabled="editSaving">
          {{ t('admin.sources.save') }}
        </button>
        <button type="button" class="btn" @click="editingId = null">
          {{ t('admin.cancel') }}
        </button>
      </div>
    </form>

    <div v-if="deleting" class="card stack" role="alertdialog" data-test="delete-source">
      <h2>{{ t('admin.sources.deleteTitle', { name: deleting.source.name }) }}</h2>
      <p>
        {{
          t('admin.sources.deleteWarning', {
            agency: deleting.agencyName,
            n: formatNumber(deleting.source.lastRun?.found ?? 0, locale),
          })
        }}
      </p>
      <div class="row">
        <button
          type="button"
          class="btn btn-danger"
          :disabled="deleteBusy"
          data-test="confirm-delete-source"
          @click="confirmDelete(deleting)"
        >
          {{ t('admin.sources.deleteButton') }}
        </button>
        <button type="button" class="btn" @click="deletingId = null">
          {{ t('admin.cancel') }}
        </button>
      </div>
    </div>

    <p v-if="createdNotice" class="banner banner-ok" data-test="source-created">
      {{
        createdNotice === 'file'
          ? t('admin.sources.createdFile')
          : createdNotice === 'api'
            ? t('admin.sources.createdApi')
            : t('admin.sources.created')
      }}
    </p>
    <div v-if="agencies.length && !creating">
      <button
        type="button"
        class="btn btn-primary"
        data-test="open-create-source"
        @click="openCreate"
      >
        <AppIcon name="plus" small />{{ t('admin.sources.add') }}
      </button>
    </div>
    <form
      v-if="agencies.length && creating"
      class="card stack"
      novalidate
      data-test="create-source"
      @submit.prevent="submit"
    >
      <h2>{{ t('admin.sources.create') }}</h2>
      <div class="form-grid">
        <div class="field">
          <label for="source-agency">{{ t('admin.sources.agency') }}</label>
          <select id="source-agency" v-model="form.agencyId" class="input">
            <option v-for="agency in agencies" :key="agency.id" :value="agency.id">
              {{ agency.name }}
            </option>
          </select>
        </div>
        <div class="field">
          <label for="source-kind">{{ t('admin.sources.kind') }}</label>
          <select id="source-kind" v-model="form.kind" class="input" data-test="source-kind">
            <option value="api">{{ t('admin.sources.kinds.api') }}</option>
            <option value="website">{{ t('admin.sources.kinds.website') }}</option>
            <option value="file">{{ t('admin.sources.kinds.file') }}</option>
          </select>
        </div>
        <template v-if="form.kind === 'api'">
          <div class="field">
            <label for="source-api-url">{{ t('admin.sources.apiUrl') }}</label>
            <input
              id="source-api-url"
              v-model="form.apiUrl"
              class="input"
              dir="ltr"
              inputmode="url"
              placeholder="https://api.agency.com/listings"
              :aria-invalid="!!formErrors.apiUrl"
              data-test="source-api-url"
            />
            <p v-if="formErrors.apiUrl" class="error-text">{{ t(formErrors.apiUrl) }}</p>
          </div>
          <div class="field">
            <label for="source-api-key">{{ t('admin.sources.apiKey') }}</label>
            <input
              id="source-api-key"
              v-model="form.apiKey"
              class="input"
              dir="ltr"
              type="password"
              autocomplete="off"
              spellcheck="false"
              :aria-invalid="!!formErrors.apiKey"
              data-test="source-api-key"
            />
            <p v-if="formErrors.apiKey" class="error-text">{{ t(formErrors.apiKey) }}</p>
          </div>
        </template>
        <div v-if="form.kind === 'website'" class="field">
          <label for="source-url">{{ t('admin.sources.websiteUrl') }}</label>
          <input
            id="source-url"
            v-model="form.websiteUrl"
            class="input"
            dir="ltr"
            inputmode="url"
            placeholder="https://www.agency.com"
            :aria-invalid="!!formErrors.websiteUrl"
            data-test="source-url"
          />
          <p v-if="formErrors.websiteUrl" class="error-text">{{ t(formErrors.websiteUrl) }}</p>
        </div>
        <div v-if="form.kind === 'file'" class="field">
          <label for="source-file">{{ t('admin.sources.file') }}</label>
          <input
            id="source-file"
            class="input"
            type="file"
            accept=".jsonl,application/x-ndjson"
            :aria-invalid="!!formErrors.file"
            data-test="source-file"
            @change="form.file = pickedFile($event)"
          />
          <p v-if="formErrors.file" class="error-text">{{ t(formErrors.file) }}</p>
        </div>
        <div class="field">
          <label for="source-limit">{{ t('admin.sources.testLimit') }}</label>
          <input
            id="source-limit"
            v-model.number="form.testLimit"
            class="input"
            type="number"
            min="1"
            max="20000"
            inputmode="numeric"
            :placeholder="t('admin.sources.testLimitAll')"
            :aria-invalid="!!formErrors.testLimit"
            data-test="source-limit"
          />
          <p class="hint">{{ t('admin.sources.testLimitHint') }}</p>
          <p v-if="formErrors.testLimit" class="error-text">{{ t(formErrors.testLimit) }}</p>
        </div>
      </div>
      <p class="hint">
        {{
          form.kind === 'file'
            ? t('admin.sources.fileHint')
            : form.kind === 'api'
              ? t('admin.sources.apiHint')
              : t('admin.sources.websiteHint')
        }}
      </p>
      <div class="row">
        <button class="btn btn-primary" type="submit" :disabled="saving || uploadingId !== null">
          {{
            uploadingId !== null ? t('admin.sources.uploading') : t('admin.sources.createButton')
          }}
        </button>
        <button
          type="button"
          class="btn"
          data-test="cancel-create-source"
          @click="creating = false"
        >
          {{ t('admin.cancel') }}
        </button>
      </div>
    </form>
  </div>
</template>

<style scoped>
.source-cell {
  min-width: 12rem;
}

.file-name {
  overflow-wrap: anywhere;
}
</style>
