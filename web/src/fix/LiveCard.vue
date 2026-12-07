<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { VerificationSummary } from '@/api/fix'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime, formatNumber } from '@/core/format'

/**
 * "Live on the website" (architecture §5, step 6): of the fixes the agency got in an export, how many
 * the last sync found on its site. Shown once something was exported.
 */
const props = defineProps<{ summary: VerificationSummary; hideLink?: boolean }>()
const { t, locale } = useI18n()

const share = (n: number) =>
  props.summary.exported > 0 ? `${(n / props.summary.exported) * 100}%` : '0%'
const percent = computed(() =>
  props.summary.exported > 0 ? Math.floor((props.summary.live / props.summary.exported) * 100) : 0,
)
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <section class="card live" data-test="live-card">
    <div class="row wrap head">
      <h2><AppIcon name="globe" />{{ t('fix.live.title') }}</h2>
      <span class="spacer"></span>
      <strong class="num">{{ n(percent) }}%</strong>
    </div>
    <div
      class="bar"
      role="progressbar"
      :aria-valuenow="summary.live"
      aria-valuemin="0"
      :aria-valuemax="summary.exported"
      :aria-label="t('fix.live.title')"
    >
      <span class="seg is-live" :style="{ inlineSize: share(summary.live) }"></span>
      <span class="seg is-waiting" :style="{ inlineSize: share(summary.notLive) }"></span>
      <span class="seg is-unchecked" :style="{ inlineSize: share(summary.notCheckedYet) }"></span>
    </div>
    <ul class="legend small">
      <li data-test="live-count">
        <i class="dot is-live"></i>{{ t('fix.live.live', { n: n(summary.live) }) }}
      </li>
      <li data-test="not-live-count">
        <i class="dot is-waiting"></i>{{ t('fix.live.notLive', { n: n(summary.notLive) }) }}
      </li>
      <li v-if="summary.notCheckedYet > 0">
        <i class="dot is-unchecked"></i
        >{{ t('fix.live.notChecked', { n: n(summary.notCheckedYet) }) }}
      </li>
      <li v-if="summary.cannotCheck > 0" class="muted">
        {{ t('fix.live.cannotCheck', { n: n(summary.cannotCheck) }) }}
      </li>
    </ul>
    <p class="small muted note">
      {{
        summary.checkedAt
          ? t('fix.live.checkedAt', { when: formatDateTime(summary.checkedAt, locale) })
          : t('fix.live.notCheckedYet')
      }}
    </p>
    <RouterLink
      v-if="!hideLink"
      :to="{ name: 'fix-live' }"
      class="btn btn-small"
      data-test="live-link"
    >
      {{
        summary.notLive > 0
          ? t('fix.live.seeWaiting', { n: n(summary.notLive) }, summary.notLive)
          : t('fix.live.seeAll')
      }}
      <AppIcon name="arrow" small flip />
    </RouterLink>
  </section>
</template>

<style scoped>
.live {
  display: flex;
  flex-direction: column;
  gap: 10px;
  align-items: stretch;
}

.live > .btn {
  align-self: flex-start;
}

.head {
  gap: 8px;
  align-items: center;
}

.head h2 {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  margin: 0;
  font-size: 17px;
}

.bar {
  display: flex;
  overflow: hidden;
  block-size: 12px;
  border-radius: 999px;
  background: var(--line2);
}

.seg {
  block-size: 100%;
  transition: inline-size 0.3s ease;
}

.is-live {
  background: var(--ok);
}

.is-waiting {
  background: var(--amber);
}

.is-unchecked {
  background: var(--sea-tint);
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

.note {
  margin: 0;
}
</style>
