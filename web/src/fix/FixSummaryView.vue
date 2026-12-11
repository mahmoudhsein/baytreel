<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getOverview, type FixOverview } from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import { formatNumber } from '@/core/format'
import { useFixCountsStore } from '@/core/stores/fixCounts'
import RunCard from './RunCard.vue'
import FixHistory from './FixHistory.vue'
import LiveCard from './LiveCard.vue'
import EngagementCard from './EngagementCard.vue'

/**
 * The Fix overview: how the cleanup is going. The engagement, the catalogue at a glance, cleanup progress, the
 * Run checks card, the live check of exported fixes, and the team's recent decisions with undo. Deciding happens
 * on Review; the files for the agency are on Exports.
 */
const { t, locale } = useI18n()
const fixCounts = useFixCountsStore()

const overview = ref<FixOverview | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const history = ref<InstanceType<typeof FixHistory> | null>(null)

async function load() {
  errorKey.value = null
  try {
    overview.value = await getOverview()
    fixCounts.set(overview.value)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

onMounted(() => void load())

const progress = computed(() => overview.value?.progress)
const share = (n: number) =>
  progress.value && progress.value.total > 0 ? `${(n / progress.value.total) * 100}%` : '0%'
const percent = computed(() =>
  progress.value && progress.value.total > 0
    ? Math.floor((progress.value.handled / progress.value.total) * 100)
    : 0,
)

async function refresh() {
  await Promise.all([load(), history.value?.reload()])
}
</script>

<template>
  <div class="overview">
    <EngagementCard />
    <section class="card hero" data-test="hero">
      <p class="eyebrow"><AppIcon name="sparkle" small />{{ t('fix.overview.eyebrow') }}</p>
      <h2 class="headline">
        {{ t('fix.overview.headline') }} <InfoTip :text="t('fix.overview.sub')" data-test="sub" />
      </h2>

      <dl v-if="overview" class="stats" data-test="totals">
        <div>
          <dt>{{ t('fix.overview.checked') }}</dt>
          <dd class="num">{{ formatNumber(overview.totals.listingsChecked, locale) }}</dd>
        </div>
        <div>
          <dt>{{ t('fix.overview.fine') }}</dt>
          <dd class="num ok">{{ formatNumber(overview.totals.listingsFine, locale) }}</dd>
        </div>
        <div>
          <dt>{{ t('fix.overview.withIssues') }}</dt>
          <dd class="num">{{ formatNumber(overview.totals.listingsWithIssues, locale) }}</dd>
        </div>
        <div>
          <dt>{{ t('fix.overview.changes') }}</dt>
          <dd class="num">{{ formatNumber(overview.totals.openChanges, locale) }}</dd>
        </div>
      </dl>

      <div v-if="progress" class="progress" data-test="progress">
        <div class="row wrap progress-head">
          <strong class="small">{{ t('fix.overview.progress') }}</strong>
          <span class="small muted">{{
            t('fix.overview.handled', {
              handled: formatNumber(progress.handled, locale),
              total: formatNumber(progress.total, locale),
            })
          }}</span>
          <span class="spacer"></span>
          <strong class="small num">{{ formatNumber(percent, locale) }}%</strong>
        </div>
        <div
          class="bar"
          role="progressbar"
          :aria-valuenow="progress.handled"
          aria-valuemin="0"
          :aria-valuemax="progress.total"
          :aria-label="t('fix.overview.progress')"
        >
          <span class="seg approved" :style="{ inlineSize: share(progress.approved) }"></span>
          <span class="seg edited" :style="{ inlineSize: share(progress.edited) }"></span>
          <span class="seg rejected" :style="{ inlineSize: share(progress.rejected) }"></span>
        </div>
        <ul class="legend small muted">
          <li>
            <i class="dot approved"></i
            >{{ t('fix.overview.approved', { n: formatNumber(progress.approved, locale) }) }}
          </li>
          <li>
            <i class="dot edited"></i
            >{{ t('fix.overview.edited', { n: formatNumber(progress.edited, locale) }) }}
          </li>
          <li>
            <i class="dot rejected"></i
            >{{ t('fix.overview.rejected', { n: formatNumber(progress.rejected, locale) }) }}
          </li>
          <li v-if="progress.exported > 0">
            <AppIcon name="download" small />{{
              t('fix.overview.exported', { n: formatNumber(progress.exported, locale) })
            }}
          </li>
        </ul>
      </div>

      <div class="row wrap links">
        <RouterLink :to="{ name: 'fix-listings' }" class="btn btn-small" data-test="all-listings">
          <AppIcon name="list" small />{{ t('fix.overview.allListings') }}
        </RouterLink>
        <RouterLink :to="{ name: 'fix-exports' }" class="btn btn-small" data-test="exports-link">
          <AppIcon name="download" small />{{ t('fix.exports.open') }}
        </RouterLink>
        <RouterLink :to="{ name: 'fix-report' }" class="btn btn-small" data-test="report-link">
          <AppIcon name="chart" small />{{ t('fix.report.open') }}
        </RouterLink>
      </div>
    </section>

    <LiveCard
      v-if="overview && overview.verification.exported > 0"
      :summary="overview.verification"
    />

    <RunCard @finished="refresh" />

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading" class="muted">{{ t('admin.loading') }}</p>

    <FixHistory ref="history" class="history" @changed="load" />
  </div>
</template>

<style scoped>
.overview {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.hero {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  margin: 0;
  color: var(--sea);
  font-size: 13px;
  font-weight: 600;
  letter-spacing: 0.04em;
  text-transform: uppercase;
}

.headline {
  margin: 0;
  font-size: clamp(22px, 3.2vw, 30px);
  line-height: 1.2;
}

.stats {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px 20px;
  margin: 4px 0 0;
  padding-block: 14px;
  border-block: 1px solid var(--line);
}

@media (min-width: 720px) {
  .stats {
    grid-template-columns: repeat(4, minmax(0, 1fr));
  }
}

.stats dt {
  color: var(--soft);
  font-size: 14px;
}

.stats dd {
  margin: 2px 0 0;
  font-size: clamp(24px, 3vw, 32px);
  font-weight: 700;
  line-height: 1.1;
}

.stats dd.ok {
  color: var(--ok);
}

.progress {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.progress-head {
  gap: 4px 10px;
  align-items: baseline;
}

.bar {
  display: flex;
  overflow: hidden;
  block-size: 10px;
  border-radius: 999px;
  background: var(--line2);
}

.seg {
  block-size: 100%;
  transition: inline-size 0.3s ease;
}

.approved {
  background: var(--ok);
}

.edited {
  background: var(--sea);
}

.rejected {
  background: var(--slate);
}

.legend {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 16px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.legend li {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}

.dot {
  display: inline-block;
  inline-size: 9px;
  block-size: 9px;
  border-radius: 50%;
}

.links {
  gap: 8px;
}
</style>
