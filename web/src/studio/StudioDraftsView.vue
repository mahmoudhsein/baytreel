<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { getDrafts, removeDraft, type DraftStatus, type DraftSummary, type DraftsOverview } from '@/api/studio'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import ConfirmDialog from '@/core/components/ConfirmDialog.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import { formatDateTime, formatNumber } from '@/core/format'

/**
 * Studio's first page (architecture §6.1): new listings that arrived by email or note, with
 * what each one needs. Drafts themselves arrive with the next steps; the page is ready for them.
 */
const { t, locale } = useI18n()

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
    { status: 'to_review' as const, label: 'studio.drafts.filterToReview', count: c?.toReview ?? 0 },
    { status: 'held' as const, label: 'studio.drafts.filterHeld', count: c?.held ?? 0 },
    { status: 'approved' as const, label: 'studio.drafts.filterApproved', count: c?.approved ?? 0 },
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
  <section class="drafts">
    <p v-if="errorKey" class="error" role="alert" data-test="drafts-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else-if="overview">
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
        <button type="button" class="btn btn-small" data-test="drafts-copy" @click="copyAddress">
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
        <li v-for="d in items" :key="d.id" class="row">
          <RouterLink
            :to="{ name: 'studio-draft', params: { id: d.id } }"
            class="card item"
            :data-test="`draft-${d.id}`"
          >
            <span class="text">
              <b>{{ d.title }}</b>
              <span class="muted small">
                {{ d.from ? `${d.from} · ` : '' }}{{ formatDateTime(d.receivedAt, locale) }}
              </span>
            </span>
            <span class="badge">{{ t(`studio.drafts.status.${d.status}`) }}</span>
          </RouterLink>
          <button
            type="button"
            class="btn row-delete"
            :aria-label="t('studio.drafts.delete')"
            :title="t('studio.drafts.delete')"
            :data-test="`draft-delete-${d.id}`"
            @click="deleting = d"
          >
            <AppIcon name="trash" small />
          </button>
        </li>
      </ul>
      <EmptyState
        v-else
        icon="mail"
        :text="filter ? t('studio.drafts.emptyFiltered') : t('studio.drafts.empty')"
        data-test="drafts-empty"
      />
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
.drafts {
  display: flex;
  flex-direction: column;
  gap: 14px;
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

.chips {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.chip {
  padding: 6px 12px;
  border: 1px solid var(--line);
  border-radius: 999px;
  background: var(--surface, #fff);
  color: var(--ink);
  font: inherit;
  font-size: 14px;
  cursor: pointer;
}

.chip.on {
  border-color: var(--sea);
  background: var(--sea-tint);
  color: var(--sea);
  font-weight: 600;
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

.row {
  display: flex;
  align-items: stretch;
  gap: 8px;
}

.row .item {
  flex: 1;
  min-inline-size: 0;
}

.row-delete {
  flex: none;
  padding-inline: 14px;
  color: var(--soft);
}

.row-delete:hover:not(:disabled) {
  color: var(--coral);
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
