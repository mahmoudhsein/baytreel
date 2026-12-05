<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon, { type IconName } from '@/core/components/AppIcon.vue'
import { getFindingSummary, listListings } from '@/api/listings'
import { getExports } from '@/api/fix'
import { formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'

const { t, locale } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()

const agency = computed(() => auth.currentAgency)
const otherAgencies = computed(() =>
  (auth.me?.agencies ?? []).filter((a) => a.id !== agency.value?.id),
)

const today = computed(() =>
  new Intl.DateTimeFormat(locale.value === 'ar' ? 'ar' : 'en-GB', {
    weekday: 'long',
    day: 'numeric',
    month: 'long',
  }).format(new Date()),
)

const greeting = computed(() => {
  const hour = new Date().getHours()
  const part = hour < 12 ? 'morning' : hour < 18 ? 'afternoon' : 'evening'
  const name = auth.me?.name?.trim().split(/\s+/)[0]
  return name ? t(`home.greetingName.${part}`, { name }) : t(`home.greeting.${part}`)
})

interface Stats {
  listings: number
  openFindings: number
  listingsWithFindings: number
  confirmed: number
  toExport: number | null
}
const stats = ref<Stats | null>(null)
const loadingStats = ref(false)

// What's waiting for this agency: loaded again when the agency changes; a failure just hides it.
watch(
  () => [agency.value?.id, agencyStore.has('fix')] as const,
  async ([id, hasFix]) => {
    stats.value = null
    if (!id) return
    loadingStats.value = true
    try {
      const [listings, summary, exports] = await Promise.all([
        listListings({ page: 1 }),
        getFindingSummary(),
        hasFix ? getExports().catch(() => null) : Promise.resolve(null),
      ])
      if (agency.value?.id !== id) return
      const open = summary.counts.reduce((n, c) => n + c.count, 0)
      stats.value = {
        listings: listings.total,
        openFindings: open,
        listingsWithFindings: summary.listings,
        confirmed: summary.counts
          .filter((c) => c.kind === 'confirmed')
          .reduce((n, c) => n + c.count, 0),
        toExport: exports?.waiting ?? null,
      }
    } catch {
      stats.value = null
    } finally {
      if (agency.value?.id === id) loadingStats.value = false
    }
  },
  { immediate: true },
)

interface Task {
  key: string
  icon: IconName
  to: { name: string }
  title: string
  detail: string
}
const tasks = computed<Task[]>(() => {
  const s = stats.value
  if (!s) return []
  const list: Task[] = []
  if (agencyStore.has('fix') && s.openFindings > 0) {
    list.push({
      key: 'review',
      icon: 'check',
      to: { name: 'fix-queue' },
      title: t(
        'home.tasks.review',
        { n: formatNumber(s.openFindings, locale.value) },
        s.openFindings,
      ),
      detail: t('home.tasks.reviewDetail', {
        listings: formatNumber(s.listingsWithFindings, locale.value),
        confirmed: formatNumber(s.confirmed, locale.value),
      }),
    })
  }
  if (s.toExport) {
    list.push({
      key: 'export',
      icon: 'download',
      to: { name: 'fix-exports' },
      title: t('home.tasks.export', { n: formatNumber(s.toExport, locale.value) }, s.toExport),
      detail: t('home.tasks.exportDetail'),
    })
  }
  return list
})
</script>

<template>
  <section class="stack">
    <div>
      <p class="muted small date">{{ today }}</p>
      <h2 class="greeting">{{ greeting }}</h2>
    </div>

    <p v-if="!agency && !auth.isPlatformAdmin" class="banner banner-sea" data-test="no-agency">
      <AppIcon name="clock" />{{ t('home.noAgency') }}
    </p>

    <div v-if="agency" class="grid">
      <div class="card" data-test="waiting">
        <h2><AppIcon name="clock" />{{ t('home.waiting') }}</h2>
        <ul v-if="tasks.length" class="tasks">
          <li v-for="task in tasks" :key="task.key">
            <RouterLink :to="task.to" class="task" :data-test="`task-${task.key}`">
              <span class="task-icon" aria-hidden="true"><AppIcon :name="task.icon" small /></span>
              <span class="task-text">
                <strong>{{ task.title }}</strong>
                <span class="muted small">{{ task.detail }}</span>
              </span>
              <AppIcon name="arrow" class="go" />
            </RouterLink>
          </li>
        </ul>
        <p v-else-if="stats" class="muted small" data-test="nothing-waiting">
          {{ t('home.nothingWaiting') }}
        </p>
        <p v-else-if="loadingStats" class="muted small" data-test="loading">
          {{ t('admin.loading') }}
        </p>
      </div>

      <RouterLink
        v-if="stats"
        :to="{ name: 'listings' }"
        class="card stat-card"
        data-test="listings-card"
      >
        <span class="muted small">{{ t('nav.listings') }}</span>
        <strong class="big num">{{ formatNumber(stats.listings, locale) }}</strong>
        <span class="muted small">{{ t('home.listingsDetail') }}</span>
      </RouterLink>
    </div>

    <div v-if="otherAgencies.length" class="card" data-test="agencies">
      <h2>{{ t('home.otherAgencies') }}</h2>
      <ul class="agencies">
        <li v-for="item in otherAgencies" :key="item.id">
          <button type="button" class="agency" @click="auth.selectAgency(item.id)">
            <span class="agency-mark" aria-hidden="true">{{ item.name.charAt(0) }}</span>
            <span class="spacer">{{ item.name }}</span>
            <span class="badge">{{ t(`roles.${item.role}`) }}</span>
          </button>
        </li>
      </ul>
    </div>

    <RouterLink
      v-if="auth.isPlatformAdmin"
      :to="{ name: 'admin' }"
      class="card staff-link"
      data-test="admin-card"
    >
      <span class="task-icon" aria-hidden="true"><AppIcon name="shield" small /></span>
      <span class="task-text">
        <strong>{{ t('nav.admin') }}</strong>
        <span class="muted small">{{ t('home.adminHint') }}</span>
      </span>
      <AppIcon name="arrow" class="go" />
    </RouterLink>
  </section>
</template>

<style scoped>
.date {
  margin: 0;
}

.greeting {
  margin: 2px 0 0;
  font-size: 22px;
  font-weight: 600;
}

.grid {
  display: grid;
  gap: 14px;
}

@media (min-width: 960px) {
  .grid {
    grid-template-columns: minmax(0, 1.6fr) minmax(0, 1fr);
    align-items: start;
  }
}

.tasks,
.agencies {
  display: grid;
  margin: 0;
  padding: 0;
  list-style: none;
}

.tasks li + li,
.agencies li + li {
  border-block-start: 1px solid var(--line2);
}

.task,
.staff-link {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 10px 0;
  color: var(--ink);
  text-decoration: none;
}

.staff-link {
  padding: 14px;
}

.task-icon {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 34px;
  block-size: 34px;
  border-radius: 50%;
  background: var(--sea-strong);
  color: var(--on-sea);
}

.task-text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 2px;
  min-inline-size: 0;
}

/* The arrow points the way the page reads. */
.go {
  flex: none;
  color: var(--soft);
}

:dir(rtl) .go {
  transform: scaleX(-1);
}

.stat-card {
  display: flex;
  flex-direction: column;
  gap: 2px;
  color: var(--ink);
  text-decoration: none;
}

.big {
  font-size: 28px;
  font-weight: 700;
}

.agency {
  display: flex;
  align-items: center;
  gap: 10px;
  inline-size: 100%;
  padding: 10px 0;
  border: 0;
  background: none;
  color: var(--ink);
  font: inherit;
  text-align: start;
  cursor: pointer;
}

.agency-mark {
  display: grid;
  place-items: center;
  flex: none;
  inline-size: 32px;
  block-size: 32px;
  border-radius: 8px;
  background: var(--sea-tint);
  color: var(--sea);
  font-weight: 700;
}
</style>
