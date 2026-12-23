<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink, RouterView, useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon, { type IconName } from '@/core/components/AppIcon.vue'
import ImpersonationBanner from '@/core/components/ImpersonationBanner.vue'
import TopBarTools from '@/core/components/TopBarTools.vue'
import AgencyContext from '@/core/components/AgencyContext.vue'
import { resolveNavigation } from '@/router/guard'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'
import { useFixCountsStore } from '@/core/stores/fixCounts'

const { t } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()
const fixCounts = useFixCountsStore()
// Products decide which areas the navigation shows; reload them when the agency changes.
watch(
  () => (auth.isAuthenticated ? (auth.currentAgency?.id ?? null) : null),
  (id) => {
    void agencyStore.load(id)
    fixCounts.reset()
  },
  { immediate: true },
)
const route = useRoute()
const router = useRouter()

// The Fix menu numbers: read once the agency's products are known, and again after moving between Fix pages.
watch(
  () => [agencyStore.has('fix'), route.name] as const,
  ([hasFix, name], previous) => {
    if (!hasFix) return
    const justOpened = !previous?.[0]
    if (justOpened || (typeof name === 'string' && name.startsWith('fix-')))
      void fixCounts.refresh()
  },
  { immediate: true },
)

// Leaving the agency (ending the last support view) moves off pages that need one.
watch(
  () => auth.currentAgency?.id ?? null,
  () => {
    if (!auth.isAuthenticated || !auth.me) return
    // Signing in sets the agency too; the sign-in page sends the user on itself (choose agency, redirect).
    if (route.meta.guestOnly) return
    const target = resolveNavigation(route, {
      isAuthenticated: true,
      isPlatformAdmin: auth.isPlatformAdmin,
      hasAgency: auth.currentAgency !== null,
    })
    if (target !== true) void router.replace(target)
  },
)

const COLLAPSED_KEY = 'baytreel.sideCollapsed'
function readCollapsed(): boolean {
  try {
    return localStorage.getItem(COLLAPSED_KEY) === '1'
  } catch {
    return false
  }
}
/** The wide-screen side menu can shrink to icons; each browser remembers the choice. */
const collapsed = ref(readCollapsed())
function toggleCollapsed() {
  collapsed.value = !collapsed.value
  try {
    localStorage.setItem(COLLAPSED_KEY, collapsed.value ? '1' : '0')
  } catch {
    // Storage can be unavailable (private mode); the choice then lasts until reload.
  }
}

interface NavItem {
  name: string
  icon: IconName
  labelKey: string
  /** A number shown beside the name, read from the Fix counts (shown even at 0). */
  count?: 'toReview' | 'toExport'
}

// Product areas join this list as they're built; an agency only sees products it has.
const homeNav: NavItem = { name: 'home', icon: 'home', labelKey: 'nav.today' }
const listingsNav: NavItem = { name: 'listings', icon: 'list', labelKey: 'nav.listings' }
const reviewNav: NavItem = {
  name: 'fix-queue',
  icon: 'check',
  labelKey: 'nav.review',
  count: 'toReview',
}
const exportsNav: NavItem = {
  name: 'fix-exports',
  icon: 'download',
  labelKey: 'nav.exports',
  count: 'toExport',
}
const draftsNav: NavItem = { name: 'studio-drafts', icon: 'mail', labelKey: 'nav.drafts' }
const socialNav: NavItem = { name: 'studio-social', icon: 'image', labelKey: 'nav.social' }
const recentNav: NavItem = { name: 'studio-recent', icon: 'clock', labelKey: 'nav.recentPosts' }
const leadsNav: NavItem = { name: 'assistant-leads', icon: 'user', labelKey: 'nav.leads' }
const assistantSettingsNav: NavItem = {
  name: 'assistant-settings',
  icon: 'gear',
  labelKey: 'nav.assistantSettings',
}
/** The agency's own pages, in menu order. */
const agencyPages = computed<NavItem[]>(() =>
  auth.currentAgency
    ? [
        listingsNav,
        ...(agencyStore.has('fix') ? [reviewNav] : []),
        ...(agencyStore.has('studio') ? [draftsNav, socialNav, recentNav] : []),
        ...(agencyStore.has('assistant') ? [leadsNav, assistantSettingsNav] : []),
      ]
    : [],
)
/** BaytReel staff pages: one side-menu item per admin section. */
const staffNavs: NavItem[] = [
  { name: 'admin-agencies', icon: 'users', labelKey: 'admin.tabs.agencies' },
  { name: 'admin-sources', icon: 'link', labelKey: 'admin.tabs.sources' },
  { name: 'admin-jobs', icon: 'refresh', labelKey: 'admin.tabs.jobs' },
  { name: 'admin-ai-usage', icon: 'chart', labelKey: 'admin.tabs.aiUsage' },
]
const settingsNav: NavItem = { name: 'settings-profile', icon: 'gear', labelKey: 'nav.settings' }

/** Sidebar: the agency's pages and its settings sit inside the agency's box. */
const sideAgencyNav = computed<NavItem[]>(() =>
  auth.currentAgency ? [...agencyPages.value, settingsNav] : [],
)

interface NavGroup {
  id: string
  icon: IconName
  labelKey: string
  items: NavItem[]
}

/** Product pages group under their product's name (collapsible); settings stay top level. */
const navGroups = computed<NavGroup[]>(() => {
  if (!auth.currentAgency) return []
  const groups: NavGroup[] = []
  if (agencyStore.has('fix')) {
    groups.push({
      id: 'fix',
      icon: 'sparkle',
      labelKey: 'nav.fix',
      items: [listingsNav, reviewNav, exportsNav],
    })
  }
  if (agencyStore.has('studio')) {
    groups.push({
      id: 'studio',
      icon: 'image',
      labelKey: 'nav.studio',
      items: [draftsNav, socialNav, recentNav],
    })
  }
  if (agencyStore.has('assistant')) {
    groups.push({
      id: 'assistant',
      icon: 'user',
      labelKey: 'nav.assistant',
      items: [leadsNav, assistantSettingsNav],
    })
  }
  return groups
})
/** Pages that stay top level: everything the product groups do not hold. */
const sideLooseNav = computed<NavItem[]>(() =>
  sideAgencyNav.value.filter((item) => !navGroups.value.some((g) => g.items.includes(item))),
)
const openGroups = ref<Record<string, boolean>>({})
const groupChildActive = (group: NavGroup) => group.items.some((i) => isActive(i.name))
// Only one group is open at a time: opening one closes the others.
function openOnly(id: string | null) {
  for (const g of navGroups.value) openGroups.value[g.id] = g.id === id
}
function toggleGroup(id: string) {
  openOnly(openGroups.value[id] ? null : id)
}
// A group opens by itself when the page shown is one of its children; the person can still close it.
watch(
  navGroups,
  (groups) => {
    const active = groups.find(groupChildActive)
    if (active) openOnly(active.id)
  },
  { immediate: true },
)
watch(
  () => route.name,
  () => {
    const active = navGroups.value.find(groupChildActive)
    if (active) openOnly(active.id)
  },
)

/** Phone tab bar: Today, the agency's pages and More (staff pages are listed under More). */
const tabs = computed<NavItem[]>(() => [
  homeNav,
  ...agencyPages.value,
  { name: 'more', icon: 'more', labelKey: 'nav.more' },
])

// Sign-in and pages seen while signed out have no app chrome.
const bare = computed(() => !auth.isAuthenticated || route.meta.bare === true)
const title = computed(() => (route.meta.titleKey ? t(route.meta.titleKey) : ''))
const agency = computed(() => auth.currentAgency)
const initials = computed(() => {
  const name = auth.me?.name?.trim()
  if (!name) return ''
  return name
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part[0])
    .join('')
    .toUpperCase()
})

function isActive(name: string) {
  if (route.name === name) return true
  // On a phone, Settings pages live under More.
  const section = route.meta.section
  return section === name || (name === 'more' && section === 'settings')
}
</script>

<template>
  <RouterView v-if="bare" />
  <div v-else class="app" :class="{ collapsed }">
    <aside class="side">
      <div class="side-top">
        <RouterLink :to="{ name: 'home' }" class="brand" :aria-label="t('app.name')">
          <span class="brand-mark" aria-hidden="true">B</span
          ><span class="label">{{ t('app.name') }}</span>
        </RouterLink>
        <button
          type="button"
          class="btn btn-ghost collapse"
          :aria-label="collapsed ? t('nav.expand') : t('nav.collapse')"
          :title="collapsed ? t('nav.expand') : t('nav.collapse')"
          :aria-expanded="!collapsed"
          data-test="collapse"
          @click="toggleCollapsed"
        >
          <AppIcon name="sidebar" small />
        </button>
      </div>
      <div class="side-scroll">
        <nav class="nav" :aria-label="t('nav.main')">
          <RouterLink
            v-for="item in [homeNav]"
            :key="item.name"
            :to="{ name: item.name }"
            :class="{ on: isActive(item.name) }"
            :title="collapsed ? t(item.labelKey) : undefined"
            :data-test="`nav-${item.name}`"
          >
            <AppIcon :name="item.icon" /><span class="label">{{ t(item.labelKey) }}</span>
          </RouterLink>
        </nav>
        <!-- The agency's pages live inside its box, so it's clear whose pages they are. -->
        <AgencyContext :compact="collapsed">
          <nav class="nav" :aria-label="t('nav.agency')">
            <div
              v-for="group in navGroups"
              :key="group.id"
              class="group"
              :data-test="`nav-group-${group.id}`"
            >
              <button
                v-if="!collapsed"
                type="button"
                class="group-head"
                :class="{ on: groupChildActive(group) && !openGroups[group.id] }"
                :aria-expanded="!!openGroups[group.id]"
                :aria-controls="`nav-group-${group.id}-items`"
                :data-test="`nav-${group.id}`"
                @click="toggleGroup(group.id)"
              >
                <AppIcon :name="group.icon" /><span class="label">{{ t(group.labelKey) }}</span>
                <AppIcon
                  name="chevron"
                  small
                  class="caret"
                  :class="{ open: openGroups[group.id] }"
                />
              </button>
              <!-- Collapsed to icons there is no room for a heading: the pages show flat. -->
              <div
                v-show="openGroups[group.id] || collapsed"
                :id="`nav-group-${group.id}-items`"
                class="group-items"
              >
                <RouterLink
                  v-for="item in group.items"
                  :key="item.name"
                  :to="{ name: item.name }"
                  :class="{ on: isActive(item.name) }"
                  :title="collapsed ? t(item.labelKey) : undefined"
                  :data-test="`nav-${item.name}`"
                >
                  <AppIcon :name="item.icon" /><span class="label">{{ t(item.labelKey) }}</span>
                  <span v-if="item.count" class="count num" :data-test="`count-${item.count}`">{{
                    fixCounts[item.count]
                  }}</span>
                </RouterLink>
              </div>
            </div>
            <RouterLink
              v-for="item in sideLooseNav"
              :key="item.name"
              :to="{ name: item.name }"
              :class="{ on: isActive(item.name) }"
              :title="collapsed ? t(item.labelKey) : undefined"
              :data-test="`nav-${item.name}`"
            >
              <AppIcon :name="item.icon" /><span class="label">{{ t(item.labelKey) }}</span>
            </RouterLink>
          </nav>
        </AgencyContext>
        <template v-if="auth.isPlatformAdmin">
          <p class="nav-heading label">{{ t('nav.staff') }}</p>
          <nav class="nav staff" :aria-label="t('nav.staff')">
            <RouterLink
              v-for="item in staffNavs"
              :key="item.name"
              :to="{ name: item.name }"
              :class="{ on: isActive(item.name) }"
              :title="collapsed ? t(item.labelKey) : undefined"
              :data-test="`nav-${item.name}`"
            >
              <AppIcon :name="item.icon" /><span class="label">{{ t(item.labelKey) }}</span>
            </RouterLink>
          </nav>
        </template>
      </div>
      <div class="me">
        <RouterLink
          :to="{ name: 'more' }"
          class="row me-text"
          :title="t('account.title')"
          data-test="account-link"
        >
          <span
            class="avatar"
            aria-hidden="true"
            :title="collapsed ? (auth.me?.name ?? undefined) : undefined"
            ><template v-if="initials">{{ initials }}</template
            ><AppIcon v-else name="user" small
          /></span>
          <span class="me-name label">{{ auth.me?.name || auth.me?.email }}</span>
          <AppIcon name="sliders" small class="me-settings" />
        </RouterLink>
      </div>
    </aside>

    <div class="main">
      <ImpersonationBanner />
      <header class="top">
        <RouterLink :to="{ name: 'home' }" class="brand phone-only" :aria-label="t('app.name')">
          <span class="brand-mark" aria-hidden="true">B</span>
        </RouterLink>
        <h1 data-test="page-title">{{ title }}</h1>
        <TopBarTools v-if="agency" />
      </header>
      <main class="content">
        <p v-if="auth.meUnavailable" class="banner banner-bad" role="alert">
          {{ t('errors.network_error') }}
        </p>
        <!-- A new key per agency reloads the page when the admin switches support views. -->
        <RouterView :key="`${agency?.id ?? 'none'}:${route.meta.listDetail ? '' : String(route.params.id ?? '')}`" />
      </main>
      <nav class="tabbar" :aria-label="t('nav.main')">
        <RouterLink
          v-for="item in tabs"
          :key="item.name"
          :to="{ name: item.name }"
          :class="{ on: isActive(item.name) }"
        >
          <AppIcon :name="item.icon" />{{ t(item.labelKey) }}
        </RouterLink>
      </nav>
    </div>
  </div>
</template>

<style scoped>
.app {
  display: flex;
  flex-direction: column;
  min-height: 100vh;
}

.side {
  display: none;
}

.main {
  display: flex;
  flex: 1;
  flex-direction: column;
}

.top {
  position: sticky;
  inset-block-start: 0;
  z-index: 5;
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 10px 14px;
  background: var(--brand-green);
  color: var(--on-brand);
}

.top :deep(.brand-mark) {
  background: var(--on-brand);
  color: var(--brand-green);
}

.top h1 {
  flex: 1;
  overflow: hidden;
  color: inherit;
  font-size: 18px;
  line-height: 1.25;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.content {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 14px;
  padding: 14px;
  /* Room for the tab bar. */
  padding-block-end: calc(84px + env(safe-area-inset-bottom, 0px));
}

.tabbar {
  position: fixed;
  inset-inline: 0;
  inset-block-end: 0;
  z-index: 5;
  display: grid;
  grid-auto-columns: 1fr;
  grid-auto-flow: column;
  padding: 6px 4px calc(10px + env(safe-area-inset-bottom, 0px));
  background: var(--brand-green);
  border-start-start-radius: 22px;
  border-start-end-radius: 22px;
}

.tabbar a {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 2px;
  padding: 4px 0;
  color: var(--on-brand-soft);
  font-size: 12px;
  text-decoration: none;
}

.tabbar a.on {
  color: var(--on-brand);
  font-weight: 700;
}

.tabbar a:focus-visible {
  outline: 2px solid var(--on-brand);
  outline-offset: 1px;
}

.side-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 6px;
}

.collapse {
  flex: none;
  color: var(--soft);
}

.me-text {
  color: inherit;
  text-decoration: none;
  display: flex;
  flex: 1;
  align-items: center;
  gap: 8px;
  min-width: 0;
  line-height: 1.35;
  border-radius: 6px;
}

.me-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.me-settings {
  flex: none;
  color: var(--muted, currentColor);
}

.me-text:hover .me-settings,
.me-text:focus-visible .me-settings {
  color: inherit;
}

.me-text:focus-visible {
  outline: 2px solid var(--sea, currentColor);
  outline-offset: 2px;
}

.nav {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.nav a {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 8px 10px;
  border-radius: var(--radius-sm);
  color: var(--ink);
  font-size: 15px;
  font-weight: 500;
  text-decoration: none;
}

.nav a .count {
  margin-inline-start: auto;
  padding: 0 7px;
  border-radius: 999px;
  background: var(--brand-active);
  color: var(--on-brand);
  font-size: 12px;
  font-weight: 700;
}

.collapsed .nav a .count {
  display: none;
}

.nav a:hover,
.group-head:hover {
  background: var(--brand-hover);
  color: var(--on-brand);
}

.group-head {
  display: flex;
  align-items: center;
  gap: 8px;
  inline-size: 100%;
  padding: 8px;
  border: 0;
  border-radius: var(--radius-sm);
  background: none;
  color: var(--ink);
  font: inherit;
  font-size: 14px;
  text-align: start;
  cursor: pointer;
}

.group-head.on {
  background: var(--brand-active);
  color: var(--on-brand);
  font-weight: 600;
}

.group-head .label {
  flex: 1;
  min-inline-size: 0;
  white-space: nowrap;
}

.caret {
  transition: transform 0.15s;
}

.caret.open {
  transform: rotate(180deg);
}

.group-items {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin-block-start: 2px;
  margin-inline-start: 12px;
  padding-inline-start: 6px;
  border-inline-start: 1px solid var(--line);
}

.group-items a {
  gap: 8px;
  padding-inline: 8px;
  font-size: 14px;
}

.group-items a .label {
  white-space: nowrap;
}

.collapsed .group-items {
  margin-inline-start: 0;
  padding-inline-start: 0;
  border-inline-start: 0;
}

.nav a.on {
  background: var(--brand-active);
  color: var(--on-brand);
  font-weight: 600;
}

.nav a.on .count {
  background: var(--brand-green-deep);
}

.nav a:focus-visible,
.group-head:focus-visible {
  outline: 2px solid var(--on-brand);
  outline-offset: 1px;
}

.nav-heading {
  margin: 12px 10px 0;
  color: var(--on-brand-soft);
  font-size: 11px;
  font-weight: 700;
  letter-spacing: 0.08em;
  text-transform: uppercase;
}

.me {
  display: grid;
  gap: 8px;
  flex: none;
  margin-block-start: auto;
  padding: 8px;
  font-size: 14px;
}

.avatar {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 32px;
  block-size: 32px;
  border-radius: 50%;
  background: var(--brand-active);
  color: var(--on-brand);
  font-size: 13px;
  font-weight: 600;
}

@media (min-width: 820px) {
  .app {
    display: grid;
    grid-template-columns: 260px minmax(0, 1fr);
  }

  /* Collapsed: icons only, names as tooltips. */
  .app.collapsed {
    grid-template-columns: 68px minmax(0, 1fr);
  }

  .collapsed .label {
    display: none;
  }

  .collapsed .side {
    padding-inline: 10px;
  }

  .collapsed .side-top {
    flex-direction: column;
  }

  .collapsed .nav a {
    justify-content: center;
    padding-inline: 0;
  }

  .collapsed .staff {
    margin-block-start: 8px;
    padding-block-start: 8px;
    border-block-start: 1px solid var(--line);
  }

  .collapsed .me .row {
    justify-content: center;
  }

  .side {
    position: sticky;
    inset-block-start: 0;
    display: flex;
    flex-direction: column;
    gap: 12px;
    block-size: 100vh;
    /* A classic scrollbar appears only when the groups are open tall enough: reserve its room (thin, dark) so
       opening or closing a group never changes the menu's inner width. */
    overflow: hidden;
    padding: 22px 14px;
    border-start-end-radius: 26px;
    border-end-end-radius: 26px;
    background: var(--brand-green);
    color: var(--on-brand-soft);
    /* The menu is green in both themes: the shared tokens are re-pointed for what sits inside it. */
    --ink: var(--on-brand);
    --soft: var(--on-brand-soft);
    --line: var(--brand-line);
    --card: var(--brand-green-deep);
    --bg: var(--brand-green-deep);
    --sea: var(--on-brand);
  }

  /* Only the menu items scroll; the brand row above and the user block below stay put. */
  .side-scroll {
    display: flex;
    flex: 1;
    flex-direction: column;
    gap: 12px;
    min-block-size: 0;
    overflow-x: hidden;
    overflow-y: auto;
    scrollbar-color: var(--brand-active) transparent;
    scrollbar-gutter: stable;
    scrollbar-width: thin;
  }

  .side :deep(.brand) {
    color: var(--on-brand);
  }

  .side :deep(.brand-mark) {
    border-radius: 10px;
  }

  .tabbar,
  .phone-only {
    display: none;
  }

  /* Beside the sidebar the page header stays light; the green is only the phone top bar. */
  .top {
    padding: 12px 24px;
    background: color-mix(in srgb, var(--bg) 92%, transparent);
    backdrop-filter: blur(6px);
    color: var(--ink);
  }

  .top h1 {
    font-size: 21px;
  }

  .content {
    padding: 20px 24px 32px;
  }
}
</style>
