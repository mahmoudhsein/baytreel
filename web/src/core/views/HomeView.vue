<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AppIcon, { type IconName } from '@/core/components/AppIcon.vue'
import { getFindingSummary, listListings } from '@/api/listings'
import { getExports } from '@/api/fix'
import { getLeads, type LeadSummary } from '@/api/assistant'
import { getDrafts, getPosts } from '@/api/studio'
import { formatDateTime, formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'
import { useAgencyStore } from '@/core/stores/agency'

const { t, locale } = useI18n()
const auth = useAuthStore()
const agencyStore = useAgencyStore()

const agency = computed(() => auth.currentAgency)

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

interface Activity {
  key: string
  icon: IconName
  to: { name: string; params?: Record<string, string> }
  text: string
  at: string
}
/** Product data for the cards below; each is null when the agency lacks the product or the call failed. */
const attention = ref<LeadSummary[]>([])
const newLeads = ref<number | null>(null)
const waitingLeads = ref<number | null>(null)
const draftsToReview = ref<number | null>(null)
const productFeed = ref<Activity[]>([])
const exportFeed = ref<Activity[]>([])
const activity = computed(() =>
  [...productFeed.value, ...exportFeed.value].sort((a, b) => b.at.localeCompare(a.at)).slice(0, 5),
)
const stats = ref<Stats | null>(null)
const loadingStats = ref(false)

// What's waiting for this agency: loaded again when the agency changes; a failure just hides it.
watch(
  () => [agency.value?.id, agencyStore.has('fix')] as const,
  async ([id, hasFix]) => {
    stats.value = null
    attention.value = []
    newLeads.value = waitingLeads.value = draftsToReview.value = null
    productFeed.value = []
    exportFeed.value = []
    if (!id) return
    loadProducts(id)
    loadingStats.value = true
    try {
      const [listings, summary, exports] = await Promise.all([
        listListings({ page: 1 }),
        getFindingSummary(),
        hasFix ? getExports().catch(() => null) : Promise.resolve(null),
      ])
      if (agency.value?.id !== id) return
      const done = exports?.items.find((e) => e.status === 'ready' && e.completedAt)
      if (done?.completedAt) {
        exportFeed.value = [
          {
            key: `export-${done.id}`,
            icon: 'download',
            to: { name: 'fix-exports' },
            text: t('home.activity.export', { n: formatNumber(done.rows, locale.value) }),
            at: done.completedAt,
          },
        ]
      }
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

/** Leads, drafts and posts for the cards; each failure just hides its card (background reads). */
async function loadProducts(id: string) {
  const feed: Activity[] = []
  const [leads, drafts, posts] = await Promise.all([
    agencyStore.has('assistant') ? getLeads().catch(() => null) : null,
    agencyStore.has('studio') ? getDrafts().catch(() => null) : null,
    agencyStore.has('studio') ? getPosts().catch(() => null) : null,
  ])
  if (agency.value?.id !== id) return
  if (leads) {
    newLeads.value = leads.counts.new
    waitingLeads.value = leads.counts.waiting
    attention.value = leads.items
      .filter((l) => l.status !== 'closed')
      .sort((a, b) => b.lastActivityAt.localeCompare(a.lastActivityAt))
    for (const l of leads.items.slice(0, 5)) {
      feed.push({
        key: `lead-${l.id}`,
        icon: 'chat',
        to: { name: 'assistant-lead', params: { id: l.id } },
        text: t('home.activity.lead', { name: leadName(l) }),
        at: l.lastActivityAt,
      })
    }
  }
  if (drafts) {
    draftsToReview.value = drafts.counts.toReview
    for (const d of drafts.items.slice(0, 5)) {
      feed.push({
        key: `draft-${d.id}`,
        icon: 'text',
        to: { name: 'studio-draft', params: { id: d.id } },
        text: t('home.activity.draft', { title: d.title }),
        at: d.receivedAt,
      })
    }
  }
  if (posts) {
    for (const p of posts.posts.slice(0, 5)) {
      feed.push({
        key: `post-${p.id}`,
        icon: 'instagram',
        to: { name: 'studio-post', params: { id: p.id } },
        text: t('home.activity.post', { title: p.title }),
        at: p.createdAt,
      })
    }
  }
  productFeed.value = feed
}

const leadName = (l: LeadSummary) => l.name?.trim() || t('home.activity.unnamed', { n: l.number })

const attentionShown = computed(() => attention.value.slice(0, 3))
const attentionTotal = computed(() => (newLeads.value ?? 0) + (waitingLeads.value ?? 0))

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

    <div
      v-if="
        agency &&
        (agencyStore.has('assistant') || agencyStore.has('fix') || agencyStore.has('studio'))
      "
      class="actions"
      data-test="quick-actions"
    >
      <RouterLink
        v-if="agencyStore.has('assistant')"
        :to="{ name: 'assistant-leads', query: { add: '1' } }"
        class="btn btn-primary"
        data-test="action-add-lead"
      >
        {{ t('home.actions.addLead') }}
      </RouterLink>
      <RouterLink
        v-if="agencyStore.has('fix')"
        :to="{ name: 'fix-queue' }"
        class="btn"
        data-test="action-review"
      >
        {{ t('home.actions.review') }}
      </RouterLink>
      <RouterLink
        v-if="agencyStore.has('studio')"
        :to="{ name: 'studio-social' }"
        class="btn"
        data-test="action-post"
      >
        {{ t('home.actions.post') }}
      </RouterLink>
    </div>

    <div v-if="agency && stats" class="minis" data-test="minis">
      <RouterLink :to="{ name: 'listings' }" class="card mini" data-test="listings-card">
        <span class="muted small">{{ t('nav.listings') }}</span>
        <strong class="big num">{{ formatNumber(stats.listings, locale) }}</strong>
      </RouterLink>
      <RouterLink
        v-if="agencyStore.has('fix')"
        :to="{ name: 'fix-queue' }"
        class="card mini"
        data-test="fix-card"
      >
        <span class="muted small">{{ t('products.fix') }}</span>
        <strong class="big num">{{ formatNumber(stats.openFindings, locale) }}</strong>
        <span class="muted small">{{ t('home.mini.findings') }}</span>
      </RouterLink>
      <RouterLink
        v-if="agencyStore.has('studio') && draftsToReview !== null"
        :to="{ name: 'studio-drafts' }"
        class="card mini"
        data-test="studio-card"
      >
        <span class="muted small">{{ t('products.studio') }}</span>
        <strong class="big num">{{ formatNumber(draftsToReview, locale) }}</strong>
        <span class="muted small">{{ t('home.mini.drafts') }}</span>
      </RouterLink>
      <RouterLink
        v-if="agencyStore.has('assistant') && newLeads !== null"
        :to="{ name: 'assistant-leads' }"
        class="card mini"
        data-test="assistant-card"
      >
        <span class="muted small">{{ t('products.assistant') }}</span>
        <strong class="big num">{{ formatNumber(newLeads, locale) }}</strong>
        <span class="muted small">{{ t('home.mini.leads') }}</span>
      </RouterLink>
    </div>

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

      <div v-if="newLeads !== null" class="card" data-test="leads-attention">
        <h2><AppIcon name="chat" />{{ t('home.leads.title') }}</h2>
        <ul v-if="attentionShown.length" class="tasks">
          <li v-for="lead in attentionShown" :key="lead.id">
            <RouterLink
              :to="{ name: 'assistant-lead', params: { id: lead.id } }"
              class="task"
              :data-test="`lead-${lead.id}`"
            >
              <span class="task-text">
                <strong>{{ leadName(lead) }}</strong>
                <span class="muted small clip">{{ lead.lastMessage || '–' }}</span>
              </span>
              <AppIcon name="arrow" class="go" />
            </RouterLink>
          </li>
        </ul>
        <p v-else class="muted small" data-test="no-leads">{{ t('home.leads.none') }}</p>
        <RouterLink
          v-if="attentionTotal > attentionShown.length"
          :to="{ name: 'assistant-leads' }"
          class="more-link small"
        >
          {{ t('home.leads.all', { n: formatNumber(attentionTotal, locale) }) }}
        </RouterLink>
      </div>

      <div v-if="activity.length" class="card" data-test="activity">
        <h2><AppIcon name="refresh" />{{ t('home.activity.title') }}</h2>
        <ul class="tasks">
          <li v-for="item in activity" :key="item.key">
            <RouterLink :to="item.to" class="task">
              <span class="task-icon" aria-hidden="true"><AppIcon :name="item.icon" small /></span>
              <span class="task-text">
                <strong class="clip">{{ item.text }}</strong>
                <span class="muted small">{{ formatDateTime(item.at, locale) }}</span>
              </span>
            </RouterLink>
          </li>
        </ul>
      </div>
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

.stack {
  gap: 20px;
}

.actions {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
}

.minis,
.grid {
  display: grid;
  gap: 16px;
}

.minis {
  grid-template-columns: repeat(2, minmax(0, 1fr));
}

@media (min-width: 700px) {
  .minis {
    grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
  }
  .grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    align-items: start;
  }
}

@media (min-width: 1100px) {
  .grid {
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }
}

.mini {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 18px;
  color: var(--ink);
  text-decoration: none;
}

.clip {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.more-link {
  display: inline-block;
  margin-block-start: 8px;
  color: var(--brand-green);
  text-decoration: none;
}

.tasks {
  display: grid;
  margin: 0;
  padding: 0;
  list-style: none;
}

.tasks li + li {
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

.big {
  font-size: 28px;
  font-weight: 700;
}
</style>
