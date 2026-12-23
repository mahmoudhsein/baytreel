<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getDrafts, removeDraft, type DraftStatus, type DraftSummary, type DraftsOverview } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import ConfirmDialog from '@/core/components/ConfirmDialog.vue'
import RowDeleteButton from '@/core/components/RowDeleteButton.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import StudioNewNoteView from './StudioNewNoteView.vue'
import { formatDateTime, formatNumber } from '@/core/format'

/**
 * Studio's first page (architecture §6.1): new listings that arrived by email or note, with
 * what each one needs. Drafts themselves arrive with the next steps; the page is ready for them.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
/** Like the Assistant: the list stays on screen and the draft (or the New draft composer) opens beside it. */
const openId = computed(() => (typeof route.params.id === 'string' ? route.params.id : null))
const adding = computed(() => route.name === 'studio-new')

const overview = ref<DraftsOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const filter = ref<DraftStatus | null>(null)
const copied = ref(false)
const deleting = ref<DraftSummary | null>(null)
const removing = ref(false)

async function remove() {
  const draft = deleting.value
  if (!draft) return
  removing.value = true
  errorKey.value = null
  try {
    await removeDraft(draft.id)
    deleting.value = null
    if (openId.value === draft.id) await router.push({ name: 'studio-drafts' })
    overview.value = await getDrafts()
  } catch (e) {
    deleting.value = null
    errorKey.value = errorMessageKey(e)
  } finally {
    removing.value = false
  }
}

const filters = computed(() => {
  const c = overview.value?.counts
  return [
    { status: 'exported' as const, label: 'studio.drafts.filterExported', count: c?.exported ?? 0 },
  ]
})
const items = computed(() =>
  (overview.value?.items ?? []).filter((d) => !filter.value || d.status === filter.value),
)

function toggle(status: DraftStatus) {
  filter.value = filter.value === status ? null : status
}

async function copyAddress() {
  if (!overview.value?.inboxAddress) return
  try {
    await navigator.clipboard.writeText(overview.value.inboxAddress)
    copied.value = true
    setTimeout(() => (copied.value = false), 2000)
  } catch {
    // Clipboard can be blocked; the address stays on screen to copy by hand.
  }
}

/** Reload the list after a draft is made, becomes ready or is changed on the right. */
async function refresh() {
  try {
    overview.value = await getDrafts()
  } catch {
    // The list is a background read here; the open draft shows its own errors.
  }
}

onMounted(async () => {
  try {
    overview.value = await getDrafts()
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="shell" :class="{ 'has-draft': openId || adding }">
    <p v-if="errorKey" class="error-text" role="alert" data-test="drafts-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
      <div class="list-pane">
      <div class="top">
        <RouterLink :to="{ name: 'studio-new' }" class="btn btn-primary" data-test="drafts-new">
          <AppIcon name="plus" small />{{ t('studio.drafts.new') }}
        </RouterLink>
      </div>
      <div v-if="overview.inboxAddress" class="card inbox" data-test="drafts-inbox">
        <span class="mark" aria-hidden="true"><AppIcon name="mail" /></span>
        <span class="text">
          <span class="muted small">{{ t('studio.drafts.inboxLabel') }}</span>
          <bdi dir="ltr" class="address">{{ overview.inboxAddress }}</bdi>
        </span>
        <button type="button" class="btn" data-test="drafts-copy" @click="copyAddress">
          <AppIcon name="copy" small />{{ copied ? t('studio.drafts.copied') : t('studio.drafts.copy') }}
        </button>
      </div>

      <div class="chips" role="group">
        <button
          v-for="f in filters"
          :key="f.status"
          type="button"
          class="chip"
          :class="{ on: filter === f.status }"
          :aria-pressed="filter === f.status"
          :data-test="`drafts-filter-${f.status}`"
          @click="toggle(f.status)"
        >
          {{ t(f.label) }} <bdi>{{ formatNumber(f.count, locale) }}</bdi>
        </button>
      </div>

      <ul v-if="items.length" class="list" data-test="drafts-list">
        <li v-for="d in items" :key="d.id" class="listing-row">
          <RouterLink
            :to="{ name: 'studio-draft', params: { id: d.id } }"
            class="card item"
            :class="{ 'has-post': d.status === 'ready', open: d.id === openId }"
            :data-test="`draft-${d.id}`"
          >
            <span class="mark" aria-hidden="true"><AppIcon name="mail" /></span>
            <span class="text">
              <b class="name">{{ d.title }}</b>
              <span class="muted small">
                {{ d.from ? `${d.from} · ` : '' }}{{ formatDateTime(d.receivedAt, locale) }}
              </span>
            </span>
            <span v-if="d.status !== 'to_review' && d.status !== 'ready'" class="badge">{{ t(`studio.drafts.status.${d.status}`) }}</span>
          </RouterLink>
          <RouterLink
            v-if="d.status === 'ready'"
            :to="{ name: 'studio-post-new', params: { draftId: d.id } }"
            class="btn btn-primary post"
            :data-test="`draft-post-${d.id}`"
          >
            <AppIcon name="image" small />{{ t('studio.social.make') }}
          </RouterLink>
          <RowDeleteButton
            :label="t('studio.drafts.delete')"
            :class="{ 'del-low': d.status === 'ready' }"
            :data-test="`draft-delete-${d.id}`"
            @click="deleting = d"
          />
        </li>
      </ul>
      <EmptyState
        v-else
        icon="mail"
        :text="filter ? t('studio.drafts.emptyFiltered') : t('studio.drafts.empty')"
        data-test="drafts-empty"
      />
      </div>
      <StudioNewNoteView v-if="openId || adding" :key="openId ?? 'new'" :open-id="openId ?? undefined" class="detail" @changed="refresh" />
      <EmptyState class="pick card" icon="mail" plain :text="t('studio.drafts.pick')" data-test="drafts-pick" v-else />
    </template>
    <ConfirmDialog
      :open="deleting !== null"
      :title="t('studio.drafts.deleteTitle')"
      :message="t('studio.drafts.deleteText', { title: deleting?.title ?? '' })"
      :confirm-label="t('studio.drafts.delete')"
      :cancel-label="t('studio.drafts.keep')"
      :busy="removing"
      @confirm="remove"
      @cancel="deleting = null"
    />
  </section>
</template>

<style scoped>
.shell {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 14px;
  align-items: start;
}

/* On a phone one pane at a time: the list, or the open draft. */
.shell.has-draft .list-pane {
  display: none;
}

.list-pane {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-inline-size: 0;
}

.pick {
  display: none;
  align-self: stretch;
}

@media (min-width: 820px) {
  .shell {
    grid-template-columns: 340px minmax(0, 1fr);
  }

  .shell.has-draft .list-pane,
  .pick {
    display: flex;
  }
}

.inbox {
  display: flex;
  align-items: center;
  gap: 12px;
  flex-wrap: wrap;
}

.mark {
  display: grid;
  place-items: center;
  inline-size: 40px;
  block-size: 40px;
  border-radius: 12px;
  background: var(--sea-tint);
  color: var(--sea);
}

.text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-inline-size: 0;
}

.address {
  font-weight: 600;
  overflow-wrap: anywhere;
}




.list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.top {
  display: flex;
  justify-content: flex-start;
}

.listing-row {
  position: relative;
}

.listing-row .item {
  inline-size: 100%;
  min-block-size: 68px;
  transition: box-shadow 0.15s, border-color 0.15s;
  padding-inline-end: 56px;
}
.listing-row .item.has-post {
  padding-block-end: 60px;
}

.listing-row .post {
  position: absolute;
  inset-block-end: 8px;
  inset-inline-end: 56px;
}

.listing-row .del-low {
  inset-block-start: auto;
  inset-block-end: 4px;
  transform: none;
}

.item.open {
  border-color: var(--sea);
  background: var(--sea-tint);
}

.name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.item .mark {
  flex: none;
}

.item:hover {
  border-color: color-mix(in srgb, var(--sea) 40%, var(--line));
}

.item {
  color: inherit;
  text-decoration: none;
  display: flex;
  align-items: center;
  gap: 12px;
}

.badge {
  padding: 2px 10px;
  border-radius: 999px;
  background: var(--sea-tint);
  color: var(--sea);
  font-size: 13px;
  white-space: nowrap;
}

.small {
  font-size: 13px;
}
</style>
