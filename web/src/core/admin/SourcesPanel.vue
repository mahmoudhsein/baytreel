<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  createSource,
  listAgencies,
  listSources,
  FileTooLargeError,
  syncSource,
  updateSourceConfig,
  uploadSourceFile,
  type AdminAgency,
  type AdminSource,
  type SourceKind,
} from '@/api/admin'
import AppIcon from '@/core/components/AppIcon.vue'
import { ApiError } from '@/api/client'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import { formatDateTime, formatNumber } from '@/core/format'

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

/** A website is added by its address alone; its reader map is set later from the source's row. */
const form = reactive({
  agencyId: '',
  kind: 'website' as SourceKind,
  websiteUrl: '',
})
const formErrors = ref<Record<string, string>>({})
const saving = ref(false)
const createdNotice = ref<'website' | 'file' | null>(null)
/** The new-source form stays closed until asked for, so the page leads with the sources. */
const creating = ref(false)

function openCreate() {
  createdNotice.value = null
  formErrors.value = {}
  creating.value = true
}
const uploadingId = ref<string | null>(null)
const uploadNotice = ref<string | null>(null)

async function upload(row: AdminSource, event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  errorKey.value = null
  uploadNotice.value = null
  uploadingId.value = row.source.id
  try {
    await uploadSourceFile(row.source.id, file)
    uploadNotice.value = row.source.name
    await load()
  } catch (error) {
    errorKey.value =
      error instanceof FileTooLargeError ? 'admin.sources.fileTooLarge' : errorMessageKey(error)
  } finally {
    uploadingId.value = null
  }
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

onMounted(load)

/** A file source syncs only once it has a file; uploading alone never syncs. */
const needsFile = (row: AdminSource) => row.source.kind === 'file' && !row.source.fileUploadedAt

/** A website added by its address reads nothing until its reader map is set. */
const needsReader = (row: AdminSource) =>
  row.source.kind === 'website' && row.source.readerSetUp === false

const cannotSyncReason = (row: AdminSource) =>
  needsFile(row)
    ? t('admin.sources.syncNeedsFile')
    : needsReader(row)
      ? t('admin.sources.syncNeedsReader')
      : undefined

async function sync(row: AdminSource) {
  errorKey.value = null
  syncNotice.value = null
  try {
    await syncSource(row.source.id)
    syncNotice.value = row.source.name
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  }
}

const configKey = (code: string) =>
  te(`admin.sources.config.${code}`) ? `admin.sources.config.${code}` : 'validation.unsupported'

/** The reader settings editor, opened from a website source's row (for whoever sets up readers). */
const editingId = ref<string | null>(null)
const configText = ref('')
const configErrors = ref<string[]>([])
const savingConfig = ref(false)
const configNotice = ref<string | null>(null)

function editReader(row: AdminSource) {
  configNotice.value = null
  configErrors.value = []
  configText.value = ''
  editingId.value = editingId.value === row.source.id ? null : row.source.id
}

async function saveReader(row: AdminSource) {
  configErrors.value = []
  let config: unknown
  try {
    config = JSON.parse(configText.value)
  } catch {
    config = null
  }
  if (!config || typeof config !== 'object' || Array.isArray(config)) {
    configErrors.value = ['invalid_config']
    return
  }
  savingConfig.value = true
  try {
    await updateSourceConfig(row.source.id, config as Record<string, unknown>)
    configNotice.value = row.source.name
    editingId.value = null
    await load()
  } catch (error) {
    if (error instanceof ApiError && error.fieldErrors.config)
      configErrors.value = error.fieldErrors.config
    else errorKey.value = errorMessageKey(error)
  } finally {
    savingConfig.value = false
  }
}

async function submit() {
  formErrors.value = {}
  errorKey.value = null
  createdNotice.value = null
  saving.value = true
  try {
    const website = form.kind === 'website'
    await createSource(form.agencyId, {
      kind: form.kind,
      websiteUrl: website ? form.websiteUrl.trim() : undefined,
    })
    createdNotice.value = form.kind
    creating.value = false
    form.websiteUrl = ''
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
    <p v-if="configNotice" class="banner banner-ok" data-test="reader-saved">
      {{ t('admin.sources.readerSaved', { name: configNotice }) }}
    </p>
    <p v-if="syncNotice" class="banner banner-ok">
      {{ t('admin.sources.syncQueued', { name: syncNotice }) }}
    </p>
    <p v-if="uploadNotice" class="banner banner-ok" data-test="upload-notice">
      {{ t('admin.sources.uploaded', { name: uploadNotice }) }}
    </p>
    <p v-if="loading" class="muted">{{ t('admin.loading') }}</p>
    <p v-else-if="sources.length === 0" class="empty">{{ t('admin.sources.empty') }}</p>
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
                v-if="needsReader(row)"
                class="badge badge-amber"
                :data-test="`needs-reader-${row.source.id}`"
                >{{ t('admin.sources.readerNotSetUp') }}</span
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
                  v-if="row.source.lastRun.incompleteReasons.length"
                  class="muted small"
                  dir="ltr"
                >
                  {{ row.source.lastRun.incompleteReasons.join(', ') }}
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
            <td class="actions">
              <label v-if="row.source.kind === 'file'" class="btn btn-small">
                <AppIcon name="upload" small />{{
                  uploadingId === row.source.id
                    ? t('admin.sources.uploading')
                    : t('admin.sources.upload')
                }}
                <input
                  type="file"
                  accept=".jsonl,application/x-ndjson"
                  class="visually-hidden"
                  :disabled="uploadingId !== null"
                  :data-test="`upload-${row.source.id}`"
                  @change="upload(row, $event)"
                />
              </label>
              <button
                v-if="row.source.kind === 'website'"
                type="button"
                class="btn btn-small btn-ghost"
                :data-test="`reader-${row.source.id}`"
                @click="editReader(row)"
              >
                {{ t('admin.sources.readerSettings') }}
              </button>
              <button
                type="button"
                class="btn btn-small"
                :data-test="`sync-${row.source.id}`"
                :disabled="!!cannotSyncReason(row)"
                :title="cannotSyncReason(row)"
                @click="sync(row)"
              >
                <AppIcon name="refresh" small />{{ t('admin.sources.syncNow') }}
              </button>
            </td>
          </tr>
          <tr v-if="editingId" class="reader-row" data-test="reader-editor">
            <td colspan="6">
              <template v-for="row in sources" :key="row.source.id">
                <div v-if="row.source.id === editingId" class="stack">
                  <label :for="`reader-${row.source.id}-config`">{{
                    t('admin.sources.readerSettingsFor', { name: row.source.name })
                  }}</label>
                  <textarea
                    :id="`reader-${row.source.id}-config`"
                    v-model="configText"
                    class="input code"
                    dir="ltr"
                    spellcheck="false"
                    data-test="reader-config"
                  />
                  <p class="hint">{{ t('admin.sources.configHint') }}</p>
                  <p
                    v-for="code in configErrors"
                    :key="code"
                    class="error-text"
                    data-test="config-error"
                  >
                    {{ t(configKey(code)) }}
                  </p>
                  <div class="row">
                    <button
                      type="button"
                      class="btn btn-small btn-primary"
                      :disabled="savingConfig"
                      data-test="save-reader"
                      @click="saveReader(row)"
                    >
                      {{ t('admin.sources.saveReader') }}
                    </button>
                    <button type="button" class="btn btn-small" @click="editingId = null">
                      {{ t('admin.cancel') }}
                    </button>
                  </div>
                </div>
              </template>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <p v-if="createdNotice" class="banner banner-ok" data-test="source-created">
      {{ createdNotice === 'file' ? t('admin.sources.createdFile') : t('admin.sources.created') }}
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
            <option value="website">{{ t('admin.sources.kinds.website') }}</option>
            <option value="file">{{ t('admin.sources.kinds.file') }}</option>
          </select>
        </div>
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
      </div>
      <p class="hint">
        {{ form.kind === 'file' ? t('admin.sources.fileHint') : t('admin.sources.websiteHint') }}
      </p>
      <div class="row">
        <button class="btn btn-primary" type="submit" :disabled="saving">
          {{ t('admin.sources.createButton') }}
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
.actions {
  display: flex;
  gap: 0.5rem;
  flex-wrap: wrap;
}

.source-cell {
  min-width: 12rem;
}

.file-name {
  overflow-wrap: anywhere;
}
</style>
