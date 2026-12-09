<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getEngagement, type FixEngagement } from '@/api/fix'
import { formatDateTime, formatNumber, formatUsd } from '@/core/format'
import AppIcon from '@/core/components/AppIcon.vue'
import EngagementStages from './EngagementStages.vue'

/**
 * The agency's cleanup at a glance (design "Fix: engagement overview"): what was agreed and where it
 * stands, from run to report. Shows nothing before a cleanup is agreed. The price is never shown to
 * agency users (the API leaves it out); it only arrives in a platform admin's support view.
 */
const { t, locale } = useI18n()
const engagement = ref<FixEngagement | null>(null)

onMounted(async () => {
  try {
    engagement.value = (await getEngagement()).current
  } catch {
    // The overview works without it.
  }
})

const badge: Record<FixEngagement['status'], string> = {
  agreed: 'badge-sea',
  closed: 'badge-ok',
  cancelled: '',
}
</script>

<template>
  <section v-if="engagement" class="card stack engagement" data-test="engagement">
    <div class="row wrap">
      <div class="spacer">
        <div class="small muted">{{ t('fix.engagement.title') }}</div>
        <strong class="scope">
          {{ engagement.scope }} ·
          {{ t('fix.engagement.listings', { n: formatNumber(engagement.listings, locale) }) }}
        </strong>
      </div>
      <span :class="['badge', badge[engagement.status]]" data-test="engagement-status">
        {{ t(`fix.engagement.status.${engagement.status}`) }}
      </span>
    </div>
    <EngagementStages v-if="engagement.status !== 'cancelled'" :stages="engagement.stages" />
    <p class="small muted line">
      <span v-if="engagement.agreedPriceUsd != null" data-test="engagement-price">
        {{ t('fix.engagement.price', { price: formatUsd(engagement.agreedPriceUsd, locale, 0) }) }}
        ·
      </span>
      <span v-if="engagement.includesReRun">{{ t('fix.engagement.reRun') }} · </span>
      <span v-if="engagement.closedAt">{{
        t('fix.engagement.closedOn', { date: formatDateTime(engagement.closedAt, locale) })
      }}</span>
      <span v-else>{{
        t('fix.engagement.agreedOn', { date: formatDateTime(engagement.createdAt, locale) })
      }}</span>
      <RouterLink
        v-if="engagement.closingReport"
        :to="{ name: 'fix-report' }"
        class="report-link"
        data-test="closing-report"
      >
        <AppIcon name="chart" small />{{ t('fix.engagement.closingReport') }}
      </RouterLink>
    </p>
  </section>
</template>

<style scoped>
.scope {
  font-size: 17px;
}

.line {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  align-items: center;
  margin: 0;
}

.report-link {
  display: inline-flex;
  gap: 4px;
  align-items: center;
  margin-inline-start: auto;
  color: var(--sea);
}
</style>
