<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import { formatNumber } from '@/core/format'
import { checkIcon } from '@/core/listings/findings'
import IssueGroupCard from './IssueGroupCard.vue'
import { reviewGroupKey, type ReviewCategory, type ReviewTopic } from './reviewCategories'

const props = defineProps<{
  topic: ReviewTopic
  skipped?: boolean
  returnQuery: { category: ReviewCategory }
}>()
const emit = defineEmits<{ skip: []; unskip: [] }>()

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

const reviewTarget = computed(() => ({
  name: 'fix-group',
  params: { kind: 'topic', code: props.topic.id },
  query: {
    ...props.returnQuery,
    groups: props.topic.groups.map(reviewGroupKey).join(','),
  },
}))
function skipTopic() {
  emit('skip')
}
function restoreTopic() {
  emit('unskip')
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
    <template v-if="consolidated">
      <IssueGroupCard v-if="topic.groups[0]" :group="topic.groups[0]" embedded preview-only />
      <footer class="row wrap topic-actions">
        <span class="spacer"></span>
        <button v-if="skipped" type="button" class="btn" :data-test="`restore-topic-${topic.id}`" @click="restoreTopic">
          {{ t('fix.overview.unskip') }}
        </button>
        <button v-else type="button" class="btn" :data-test="`skip-topic-${topic.id}`" @click="skipTopic">
          {{ t('fix.overview.skip') }}
        </button>
        <RouterLink :to="reviewTarget" class="btn btn-primary" :data-test="`review-topic-${topic.id}`">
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
        @skip="skipTopic"
        @unskip="restoreTopic"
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

.topic-actions {
  gap: 8px;
  align-items: center;
}

.skipped {
  opacity: 0.6;
}
</style>
