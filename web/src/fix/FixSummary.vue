<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { FixOverview } from '@/api/fix'
import { formatNumber } from '@/core/format'
import EngagementCard from './EngagementCard.vue'

/**
 * How the cleanup is going, at the top of Review: the engagement, the catalogue at a glance and cleanup progress. The files
 * for the agency are on Exports.
 */
const props = defineProps<{ overview: FixOverview | null }>()
const { t, locale } = useI18n()

const progress = computed(() => props.overview?.progress)
const percent = computed(() =>
  progress.value && progress.value.total > 0
    ? Math.floor((progress.value.handled / progress.value.total) * 100)
    : 0,
)
</script>

<template>
  <div class="summary">
    <EngagementCard />
    <section v-if="overview && progress" class="line" data-test="hero">
      <p class="sentence" data-test="progress">
        <strong class="num" data-test="totals">{{
          t(
            'fix.overview.changesToReview',
            { n: formatNumber(overview.totals.openChanges, locale) },
            overview.totals.openChanges,
          )
        }}</strong>
        <span class="muted">
          ·
          {{
            t('fix.overview.doneOf', {
              handled: formatNumber(progress.handled, locale),
              total: formatNumber(progress.total, locale),
            })
          }}</span
        >
      </p>
      <div
        class="bar"
        role="progressbar"
        :aria-valuenow="progress.handled"
        aria-valuemin="0"
        :aria-valuemax="progress.total"
        :aria-label="t('fix.overview.progress')"
      >
        <span class="seg" :style="{ inlineSize: `${percent}%` }"></span>
      </div>
    </section>
  </div>
</template>

<style scoped>
.summary {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.line {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.sentence {
  margin: 0;
}

.bar {
  overflow: hidden;
  block-size: 4px;
  border-radius: 999px;
  background: var(--line2);
}

.seg {
  display: block;
  block-size: 100%;
  background: var(--sea);
  transition: inline-size 0.3s ease;
}
</style>
