<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import { formatNumber } from '@/core/format'
import { checkIcon, reviewTab } from '@/core/listings/findings'
import IssueGroupCard from './IssueGroupCard.vue'
import type { ReviewCategory, ReviewConfidence, ReviewTopic } from './reviewCategories'

const props = defineProps<{
  topic: ReviewTopic
  skipped?: boolean
  returnQuery: { category: ReviewCategory; confidence: ReviewConfidence }
}>()
type TopicGroup = ReviewTopic['groups'][number]
const emit = defineEmits<{ skip: [group: TopicGroup]; unskip: [group: TopicGroup] }>()

const { t, te, locale } = useI18n()
// A mapped topic keeps a stable heading as its findings are reviewed. A standalone check
// also gets one shared heading if it has more than one confidence group.
const consolidated = computed(() => props.topic.family !== null || props.topic.groups.length > 1)
const code = computed(() => props.topic.groups[0]?.checkCode ?? '')
const name = computed(() =>
  props.topic.family
    ? t(`fix.topics.${props.topic.family.id}`)
    : te(`fix.checks.${code.value}`)
      ? t(`fix.checks.${code.value}`)
      : code.value.replace(/_/g, ' '),
)
const about = computed(() =>
  props.topic.family
    ? t(`fix.topics.${props.topic.family.id}About`)
    : te(`fix.about.${code.value}`)
      ? t(`fix.about.${code.value}`)
      : '',
)
const icon = computed(() => props.topic.family?.icon ?? checkIcon(code.value))

// Conflicts all require the same individual decision workflow, whatever detector found them.
const unified = computed(() => props.topic.family?.id === 'information_conflicts')
const confidenceCounts = computed(() => (['sure', 'likely', 'check'] as const).map((confidence) => ({
  confidence,
  count: props.topic.groups
    .filter((group) => reviewTab({ kind: group.kind, suggestedValue: group.example.suggestedValue }) === confidence)
    .reduce((count, group) => count + group.count, 0),
})).filter(({ count }) => count > 0))
const reviewTarget = computed(() => ({
  name: 'fix-group',
  params: { kind: 'topic', code: props.topic.id },
  query: {
    ...props.returnQuery,
    groups: props.topic.groups.map((group) => `${group.kind}:${group.checkCode}`).join(','),
  },
}))
function skipTopic() {
  for (const group of props.topic.groups) emit('skip', group)
}
function restoreTopic() {
  for (const group of props.topic.groups) emit('unskip', group)
}

</script>

<template>
  <component
    :is="consolidated ? 'article' : 'div'"
    :class="consolidated ? ['card', 'topic-card', { skipped }] : undefined"
    :data-test="consolidated ? `topic-${topic.id}` : undefined"
  >
    <header v-if="consolidated" class="row wrap topic-head">
      <span class="topic-icon"><AppIcon :name="icon" small /></span>
      <h4 class="topic-name">{{ name }} <InfoTip v-if="about" :text="about" /></h4>
      <span class="muted small num" data-test="topic-count">
        {{ t('fix.topics.findings', { n: formatNumber(topic.count, locale) }, topic.count) }}
      </span>
    </header>
    <template v-if="unified">
      <div class="row wrap confidence-summary" data-test="topic-confidence">
        <span v-for="item in confidenceCounts" :key="item.confidence" :class="['certainty', item.confidence]" :data-test="`topic-confidence-${item.confidence}`">
          {{ t(`fix.tabs.pill.${item.confidence}`) }} <bdi>{{ formatNumber(item.count, locale) }}</bdi>
        </span>
      </div>
      <footer class="row wrap topic-actions">
        <span class="spacer"></span>
        <button v-if="skipped" type="button" class="btn" data-test="restore-conflicts" @click="restoreTopic">
          {{ t('fix.overview.unskip') }}
        </button>
        <button v-else type="button" class="btn" data-test="skip-conflicts" @click="skipTopic">
          {{ t('fix.overview.skip') }}
        </button>
        <RouterLink :to="reviewTarget" class="btn btn-primary" data-test="review-conflicts">
          {{ t('fix.overview.reviewOne') }}<AppIcon name="arrow" small flip />
        </RouterLink>
      </footer>
    </template>
    <template v-else>
      <IssueGroupCard
        v-for="group in topic.groups"
        :key="`${group.kind}-${group.checkCode}`"
        :group="group"
        :return-query="returnQuery"
        :skipped="skipped"
        :embedded="consolidated"
        @skip="emit('skip', group)"
        @unskip="emit('unskip', group)"
      />
    </template>
  </component>
</template>

<style scoped>
.topic-card {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.topic-head {
  gap: 8px;
  align-items: center;
}

.topic-icon {
  display: grid;
  flex: none;
  place-items: center;
  inline-size: 36px;
  block-size: 36px;
  border-radius: var(--radius-sm);
  background: var(--sea-tint);
  color: var(--sea);
}

.topic-name {
  flex: 1;
  min-inline-size: 0;
  margin: 0;
  font-size: 17px;
  overflow-wrap: anywhere;
}

.confidence-summary {
  gap: 6px;
}

.certainty {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 4px 8px;
  border-radius: var(--radius-sm);
  background: var(--slate-tint);
  color: var(--slate);
  font-size: 12px;
  font-weight: 600;
}

.certainty.likely {
  background: var(--sea-tint);
  color: var(--sea);
}

.certainty.sure {
  background: var(--ok-tint);
  color: var(--ok);
}

.topic-actions {
  gap: 8px;
  align-items: center;
}

.skipped {
  opacity: 0.6;
}
</style>
