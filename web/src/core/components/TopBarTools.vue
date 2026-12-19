<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter, type RouteLocationRaw } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/core/components/AppIcon.vue'
import { errorMessageKey } from '@/api/errors'
import { listListings, type ListingSummary } from '@/api/listings'
import { useAgencyStore } from '@/core/stores/agency'
import { useFixCountsStore } from '@/core/stores/fixCounts'
import { useHeaderFeedStore } from '@/core/stores/headerFeed'

const { t } = useI18n()
const router = useRouter()
const route = useRoute()
const agencyStore = useAgencyStore()
const fixCounts = useFixCountsStore()
const feed = useHeaderFeedStore()

const root = ref<HTMLElement | null>(null)
const input = ref<HTMLInputElement | null>(null)
const query = ref('')
const searchOpen = ref(false) // phones: the search row under the bar
const resultsOpen = ref(false)
const newOpen = ref(false)
const bellOpen = ref(false)
const active = ref(-1)
const listings = ref<ListingSummary[]>([])
const searchError = ref<string | null>(null)

const isMac = typeof navigator !== 'undefined' && /mac|iphone|ipad/i.test(navigator.platform || '')
const shortcut = isMac ? '⌘K' : 'Ctrl+K'

const hasAssistant = computed(() => agencyStore.has('assistant'))
const hasStudio = computed(() => agencyStore.has('studio'))
const hasFix = computed(() => agencyStore.has('fix'))

interface Hit {
  key: string
  label: string
  detail: string
  to: RouteLocationRaw
  kind: 'listing' | 'lead'
}

const q = computed(() => query.value.trim())

const leadHits = computed<Hit[]>(() => {
  const needle = q.value.toLowerCase()
  if (!needle || !hasAssistant.value) return []
  const digits = needle.replace(/\D/g, '')
  return feed.leads
    .filter(
      (l) =>
        (l.name ?? '').toLowerCase().includes(needle) ||
        (digits.length >= 3 && (l.phone ?? '').replace(/\D/g, '').includes(digits)),
    )
    .slice(0, 4)
    .map((l) => ({
      key: `lead-${l.id}`,
      label: l.name || `#${l.number}`,
      detail: l.phone ?? '',
      to: { name: 'assistant-lead', params: { id: l.id } },
      kind: 'lead' as const,
    }))
})

const listingHits = computed<Hit[]>(() =>
  listings.value.slice(0, 5).map((l) => ({
    key: `listing-${l.id}`,
    label: l.title || l.ref || '—',
    detail: [l.ref, l.location].filter(Boolean).join(' · '),
    to: { name: 'listing', params: { id: l.id } },
    kind: 'listing' as const,
  })),
)
const hits = computed(() => [...listingHits.value, ...leadHits.value])

let timer: ReturnType<typeof setTimeout> | undefined
let seq = 0
watch(q, (value) => {
  active.value = -1
  searchError.value = null
  clearTimeout(timer)
  if (!value) {
    listings.value = []
    seq++
    return
  }
  resultsOpen.value = true
  const mine = ++seq
  timer = setTimeout(async () => {
    try {
      const page = await listListings({ q: value })
      if (mine === seq) listings.value = page.items
    } catch (e) {
      if (mine !== seq) return
      listings.value = []
      searchError.value = errorMessageKey(e)
    }
  }, 250)
})

async function onFocus() {
  if (q.value) resultsOpen.value = true
  if (hasAssistant.value && !feed.loaded) await feed.refresh()
}

function go(to: RouteLocationRaw) {
  closeAll()
  query.value = ''
  void router.push(to)
}

function onInputKey(e: KeyboardEvent) {
  if (e.key === 'ArrowDown' && hits.value.length) {
    e.preventDefault()
    resultsOpen.value = true
    active.value = (active.value + 1) % hits.value.length
  } else if (e.key === 'ArrowUp' && hits.value.length) {
    e.preventDefault()
    active.value = (active.value - 1 + hits.value.length) % hits.value.length
  } else if (e.key === 'Enter') {
    e.preventDefault()
    const hit = hits.value[active.value] ?? (hits.value.length === 1 ? hits.value[0] : undefined)
    if (hit) go(hit.to)
    else if (q.value) go({ name: 'listings', query: { ref: q.value } })
  } else if (e.key === 'Escape') {
    resultsOpen.value = false
    searchOpen.value = false
    input.value?.blur()
  }
}

function closeAll() {
  resultsOpen.value = false
  newOpen.value = false
  bellOpen.value = false
  searchOpen.value = false
}

async function openSearch() {
  bellOpen.value = false
  newOpen.value = false
  searchOpen.value = true
  await nextTick()
  input.value?.focus()
  input.value?.select()
}

function onGlobalKey(e: KeyboardEvent) {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
    e.preventDefault()
    void openSearch()
  }
}
function onDocumentClick(e: MouseEvent) {
  if (root.value && !root.value.contains(e.target as Node)) closeAll()
}
function onMenuKey(e: KeyboardEvent) {
  if (e.key === 'Escape') {
    closeAll()
    return
  }
  if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return
  const menu = (e.currentTarget as HTMLElement).closest('.menu-wrap')
  const items = [...(menu?.querySelectorAll<HTMLElement>('[role=menuitem]') ?? [])]
  if (!items.length) return
  e.preventDefault()
  const i = items.indexOf(document.activeElement as HTMLElement)
  const next =
    e.key === 'ArrowDown' ? (i + 1) % items.length : (i - 1 + items.length) % items.length
  items[next]?.focus()
}

onMounted(() => {
  document.addEventListener('keydown', onGlobalKey)
  document.addEventListener('click', onDocumentClick)
})
onBeforeUnmount(() => {
  clearTimeout(timer)
  document.removeEventListener('keydown', onGlobalKey)
  document.removeEventListener('click', onDocumentClick)
})

// The bell's lead count is read again when the person moves between pages.
watch(
  () => route.fullPath,
  () => {
    closeAll()
    if (hasAssistant.value) void feed.refresh()
  },
)
watch(
  hasAssistant,
  (has) => {
    if (has) void feed.refresh()
    else feed.reset()
  },
  { immediate: true },
)

const alerts = computed(() => {
  const items: { key: string; to: RouteLocationRaw; text: string }[] = []
  if (hasAssistant.value && feed.newWhatsApp > 0)
    items.push({
      key: 'leads',
      to: { name: 'assistant-leads' },
      text: t('topbar.bell.leads', { n: feed.newWhatsApp }, feed.newWhatsApp),
    })
  if (hasFix.value && fixCounts.toReview > 0)
    items.push({
      key: 'findings',
      to: { name: 'fix-queue' },
      text: t('topbar.bell.findings', { n: fixCounts.toReview }, fixCounts.toReview),
    })
  return items
})
const unread = computed(
  () => (hasAssistant.value ? feed.newWhatsApp : 0) + (hasFix.value ? fixCounts.toReview : 0),
)
const unreadLabel = computed(() => (unread.value > 99 ? '99+' : String(unread.value)))

function toggleBell() {
  newOpen.value = false
  resultsOpen.value = false
  bellOpen.value = !bellOpen.value
}
function toggleNew() {
  bellOpen.value = false
  resultsOpen.value = false
  newOpen.value = !newOpen.value
}
</script>

<template>
  <div ref="root" class="tools" data-test="top-tools">
    <div class="search-wrap" :class="{ open: searchOpen }">
      <label class="search">
        <AppIcon name="search" small />
        <input
          ref="input"
          v-model="query"
          type="search"
          dir="auto"
          role="combobox"
          aria-autocomplete="list"
          :aria-expanded="resultsOpen && !!q"
          aria-controls="top-search-results"
          :aria-activedescendant="active >= 0 ? `top-hit-${active}` : undefined"
          :placeholder="t('topbar.search.placeholder')"
          :aria-label="t('topbar.search.label')"
          data-test="top-search"
          @focus="onFocus"
          @keydown="onInputKey"
        />
        <kbd class="kbd" dir="ltr" aria-hidden="true">{{ shortcut }}</kbd>
      </label>
      <ul
        v-if="resultsOpen && q"
        id="top-search-results"
        class="panel results"
        role="listbox"
        :aria-label="t('topbar.search.label')"
        data-test="top-results"
      >
        <li
          v-for="(hit, i) in hits"
          :id="`top-hit-${i}`"
          :key="hit.key"
          role="option"
          class="hit"
          :class="{ on: i === active }"
          :aria-selected="i === active"
          @mousedown.prevent
          @click="go(hit.to)"
        >
          <AppIcon :name="hit.kind === 'listing' ? 'list' : 'user'" small />
          <span class="hit-text">
            <b dir="auto">{{ hit.label }}</b>
            <small v-if="hit.detail" dir="auto">{{ hit.detail }}</small>
          </span>
          <span class="kind">{{ t(`topbar.search.${hit.kind}`) }}</span>
        </li>
        <li v-if="searchError" class="error-text" role="alert" data-test="top-search-error">
          {{ t(searchError) }}
        </li>
        <li v-if="!hits.length && !searchError" class="none" role="presentation">
          {{ t('topbar.search.none') }}
        </li>
      </ul>
    </div>

    <button
      type="button"
      class="icon-btn search-toggle"
      :aria-label="t('topbar.search.label')"
      data-test="top-search-toggle"
      @click="openSearch"
    >
      <AppIcon name="search" />
    </button>

    <div class="menu-wrap">
      <button
        type="button"
        class="icon-btn bell"
        :aria-label="
          unread ? t('topbar.bell.labelCount', { n: unread }, unread) : t('topbar.bell.label')
        "
        aria-haspopup="menu"
        :aria-expanded="bellOpen"
        data-test="top-bell"
        @click="toggleBell"
        @keydown="onMenuKey"
      >
        <AppIcon name="bell" />
        <span v-if="unread > 0" class="badge num" data-test="top-bell-count">{{
          unreadLabel
        }}</span>
      </button>
      <div
        v-if="bellOpen"
        class="panel menu"
        role="menu"
        data-test="top-bell-menu"
        @keydown="onMenuKey"
      >
        <RouterLink
          v-for="a in alerts"
          :key="a.key"
          :to="a.to"
          class="item"
          role="menuitem"
          :data-test="`top-alert-${a.key}`"
          @click="closeAll"
        >
          {{ a.text }}
        </RouterLink>
        <p v-if="!alerts.length" class="none">{{ t('topbar.bell.none') }}</p>
      </div>
    </div>

    <div v-if="hasAssistant || hasStudio" class="menu-wrap new-wrap">
      <button
        type="button"
        class="btn btn-primary"
        aria-haspopup="menu"
        :aria-expanded="newOpen"
        data-test="top-new"
        @click="toggleNew"
        @keydown="onMenuKey"
      >
        <AppIcon name="plus" small />{{ t('topbar.new.title') }}
      </button>
      <div
        v-if="newOpen"
        class="panel menu"
        role="menu"
        data-test="top-new-menu"
        @keydown="onMenuKey"
      >
        <RouterLink
          v-if="hasAssistant"
          :to="{ name: 'assistant-leads', query: { add: '1' } }"
          class="item"
          role="menuitem"
          data-test="top-new-lead"
          @click="closeAll"
        >
          <AppIcon name="user" small />{{ t('topbar.new.lead') }}
        </RouterLink>
        <RouterLink
          v-if="hasStudio"
          :to="{ name: 'studio-social' }"
          class="item"
          role="menuitem"
          data-test="top-new-post"
          @click="closeAll"
        >
          <AppIcon name="image" small />{{ t('topbar.new.post') }}
        </RouterLink>
      </div>
    </div>
  </div>
</template>

<style scoped>
.tools {
  display: flex;
  align-items: center;
  gap: 8px;
  color: var(--ink);
}

.search-wrap,
.menu-wrap {
  position: relative;
}

.search {
  display: flex;
  align-items: center;
  gap: 8px;
  box-sizing: border-box;
  inline-size: min(340px, 34vw);
  block-size: 40px;
  padding-inline: 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius-pill);
  background: var(--card);
  color: var(--soft);
}

.search:focus-within {
  outline: 3px solid color-mix(in srgb, var(--brand-green) 35%, transparent);
  border-color: var(--brand-green);
}

.search input {
  flex: 1;
  min-inline-size: 0;
  border: 0;
  outline: 0;
  background: none;
  color: var(--ink);
  font: inherit;
  font-size: 14px;
}

.kbd {
  flex: none;
  padding: 1px 6px;
  border: 1px solid var(--line);
  border-radius: 6px;
  color: var(--soft);
  font: inherit;
  font-size: 12px;
}

.search-toggle {
  display: none;
}

.panel {
  position: absolute;
  inset-block-start: calc(100% + 6px);
  inset-inline-end: 0;
  z-index: 20;
  box-sizing: border-box;
  min-inline-size: 220px;
  margin: 0;
  padding: 6px;
  list-style: none;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--card);
  box-shadow: 0 8px 24px #0f1b2d22;
  color: var(--ink);
}

.results {
  inset-inline: 0;
  min-inline-size: 320px;
  max-block-size: 70vh;
  overflow-y: auto;
}

.hit {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 8px 10px;
  border-radius: 10px;
  cursor: pointer;
}

.hit:hover,
.hit.on {
  background: color-mix(in srgb, var(--brand-green) 12%, transparent);
}

.hit-text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-inline-size: 0;
}

.hit-text b,
.hit-text small {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.hit-text small,
.kind {
  color: var(--soft);
  font-size: 12px;
}

.none {
  margin: 0;
  padding: 10px;
  color: var(--soft);
  font-size: 14px;
}

.menu .item {
  display: flex;
  align-items: center;
  gap: 8px;
  inline-size: 100%;
  box-sizing: border-box;
  padding: 10px;
  border: 0;
  border-radius: 10px;
  background: none;
  color: var(--ink);
  font: inherit;
  font-size: 14px;
  text-align: start;
  text-decoration: none;
  white-space: nowrap;
}

.menu .item:hover,
.menu .item:focus-visible {
  background: color-mix(in srgb, var(--brand-green) 12%, transparent);
  outline: none;
}

.bell {
  position: relative;
}

.badge {
  position: absolute;
  inset-block-start: -4px;
  inset-inline-end: -4px;
  min-inline-size: 18px;
  padding: 0 5px;
  box-sizing: border-box;
  border-radius: 999px;
  background: var(--coral);
  color: #fff;
  font-size: 11px;
  font-weight: 700;
  line-height: 18px;
  text-align: center;
}

@media (max-width: 819px) {
  .search-wrap {
    display: none;
  }

  .search-wrap.open {
    position: fixed;
    inset-block-start: 0;
    inset-inline: 0;
    z-index: 30;
    display: block;
    padding: 8px 14px;
    background: var(--brand-green);
  }

  .search {
    inline-size: auto;
  }

  .kbd,
  .new-wrap {
    display: none;
  }

  .search-toggle {
    display: grid;
  }

  .results {
    inset-inline: 14px;
    min-inline-size: 0;
  }
}
</style>
