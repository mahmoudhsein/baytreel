<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { IssueGroup } from '@/api/fix'
import type { Finding } from '@/api/listings'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import { formatNumber } from '@/core/format'
import {
  checkIcon,
  decisionChecks,
  fieldLabel,
  findingAction,
  findingMessage,
  isPart,
  reviewTab,
} from '@/core/listings/findings'
import type { ReviewCategory, ReviewConfidence } from './reviewCategories'

/**
 * One issue group on the review home: what it looks for, how many listings, one real before and after,
 * and two actions: skip the group for now, or review it one by one. A group that needs a decision between
 * listings (duplicates) opens the side-by-side page instead.
 */
const props = defineProps<{
  group: IssueGroup
  skipped?: boolean
  embedded?: boolean
  returnQuery?: { category: ReviewCategory; confidence: ReviewConfidence }
}>()
const emit = defineEmits<{ skip: []; unskip: [] }>()

const { t, te, locale } = useI18n()

const name = computed(() =>
  te(`fix.checks.${props.group.checkCode}`)
    ? t(`fix.checks.${props.group.checkCode}`)
    : props.group.checkCode.replace(/_/g, ' '),
)
const about = computed(() =>
  te(`fix.about.${props.group.checkCode}`) ? t(`fix.about.${props.group.checkCode}`) : '',
)

const example = computed(() => props.group.example)
const hasChange = computed(
  () => example.value.suggestedValue != null && example.value.field !== 'photos',
)
const part = computed(() => isPart(example.value))
const after = computed(() =>
  example.value.suggestedValue === '' && part.value
    ? t('fix.review.removeText')
    : example.value.suggestedValue,
)
// Without a before and after, the example says what the check found on that listing.
const message = computed(() =>
  findingMessage(
    {
      id: example.value.findingId,
      listingId: example.value.listingId,
      listingRef: example.value.listingRef,
      listingTitle: example.value.listingTitle,
      checkCode: props.group.checkCode,
      checkVersion: 0,
      kind: props.group.kind,
      severity: props.group.severity,
      source: 'rule',
      field: example.value.field,
      currentValue: example.value.currentValue,
      suggestedValue: example.value.suggestedValue,
      params: example.value.params,
      confidence: null,
      status: 'open',
      createdAt: '',
    } satisfies Finding,
    t,
    te,
  ),
)

const action = computed(() =>
  findingAction({ kind: props.group.kind, suggestedValue: props.group.example.suggestedValue }),
)
const certainty = computed(() =>
  reviewTab({ kind: props.group.kind, suggestedValue: props.group.example.suggestedValue }),
)
const isDecision = computed(() => decisionChecks.includes(props.group.checkCode))
const reviewTarget = computed(() =>
  props.group.checkCode === 'near_duplicate'
    ? { name: 'fix-duplicates', query: props.returnQuery }
    : { name: 'fix-group', params: { kind: props.group.kind, code: props.group.checkCode }, query: props.returnQuery },
)
const reviewLabel = computed(() =>
  props.group.checkCode === 'near_duplicate'
    ? t('fix.review.openDuplicates')
    : isDecision.value
      ? t('fix.overview.decideOne')
      : t('fix.overview.reviewOne'),
)
const icon = computed(() => checkIcon(props.group.checkCode))
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <article
    :class="['group', { card: !embedded, embedded, skipped: skipped && !embedded }]"
    :data-test="`group-${group.kind}-${group.checkCode}`"
  >
    <header class="row head">
      <span v-if="!embedded" :class="['icon', action]"><AppIcon :name="icon" small /></span>
      <div class="titles">
        <component :is="embedded ? 'h5' : 'h4'" class="group-title">
          {{ name }} <InfoTip v-if="about" :text="about" />
        </component>
        <span :class="['certainty', certainty]" data-test="group-confidence">
          {{ t(`fix.tabs.pill.${certainty}`) }}
        </span>
      </div>
      <span class="count num" :aria-label="String(group.count)">{{ n(group.count) }}</span>
    </header>

    <div class="example">
      <div class="row wrap example-head small muted">
        <span>{{ t('fix.overview.example') }}</span>
        <template v-if="example.listingRef">
          · <bdi class="ltr ref">{{ example.listingRef }}</bdi>
        </template>
        <template v-if="example.field"> · {{ fieldLabel(example.field, t, te) }} </template>
      </div>
      <template v-if="hasChange">
        <bdi dir="auto" class="before">{{ example.currentValue || t('listings.emptyValue') }}</bdi>
        <span class="after">
          <AppIcon name="arrow" small class="arrow" />
          <bdi dir="auto">{{ after }}</bdi>
        </span>
      </template>
      <p v-else class="message">{{ message }}</p>
    </div>

    <footer class="row wrap foot">
      <span class="small muted">
        {{ t('fix.overview.inListings', { n: n(group.listings) }, group.listings) }}
      </span>
      <span class="spacer"></span>
      <button
        v-if="skipped"
        type="button"
        class="btn"
        :data-test="`unskip-${group.checkCode}`"
        @click="emit('unskip')"
      >
        {{ t('fix.overview.unskip') }}
      </button>
      <button
        v-else
        type="button"
        class="btn"
        :data-test="`skip-${group.checkCode}`"
        @click="emit('skip')"
      >
        {{ t('fix.overview.skip') }}
      </button>
      <RouterLink
        :to="reviewTarget"
        class="btn btn-primary"
        :data-test="`review-${group.checkCode}`"
      >
        {{ reviewLabel }}<AppIcon name="arrow" small class="arrow" />
      </RouterLink>
    </footer>
  </article>
</template>

<style scoped>
.group {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.head {
  gap: 12px;
  align-items: flex-start;
}

.icon {
  display: grid;
  flex: none;
  place-items: center;
  inline-size: 36px;
  block-size: 36px;
  border-radius: var(--radius-sm);
  background: var(--sea-tint);
  color: var(--sea);
}

.icon.check {
  background: var(--slate-tint);
  color: var(--slate);
}

.titles {
  flex: 1;
  min-inline-size: 0;
}

.group-title {
  margin: 0;
  font-size: 16px;
}

.embedded {
  padding-block-start: 12px;
  border-block-start: 1px solid var(--line2);
  gap: 8px;
}

.embedded .group-title {
  font-size: 14px;
}

.embedded .example {
  padding-block: 4px;
  border: 0;
}

.certainty {
  display: inline-block;
  margin-block-start: 4px;
  padding: 2px 7px;
  border-radius: var(--radius-sm);
  background: var(--slate-tint);
  color: var(--slate);
  font-size: 12px;
  font-weight: 600;
}

.certainty.sure {
  background: var(--ok-tint);
  color: var(--ok);
}

.certainty.likely {
  background: var(--sea-tint);
  color: var(--sea);
}

.count {
  flex: none;
  color: var(--soft);
  font-size: 15px;
  font-weight: 600;
}

.example {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding-block: 10px;
  border-block: 1px solid var(--line2);
  overflow-wrap: anywhere;
}

.example-head {
  gap: 4px;
  font-weight: 600;
  letter-spacing: 0.02em;
}

.ref {
  font-weight: 700;
}

.before {
  display: -webkit-box;
  overflow: hidden;
  color: var(--soft);
  text-decoration: line-through;
  text-decoration-color: color-mix(in srgb, var(--coral) 70%, transparent);
  white-space: pre-line;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 3;
}

.after {
  display: flex;
  gap: 6px;
  align-items: flex-start;
  color: var(--ok);
  font-weight: 600;
}

.after .arrow {
  flex: none;
  margin-block-start: 3px;
}

.message {
  margin: 0;
  font-weight: 600;
}

.foot {
  gap: 8px;
  align-items: center;
}

.foot > .small {
  display: inline-flex;
  flex-wrap: wrap;
  gap: 6px;
  align-items: center;
}

.btn .arrow {
  margin-inline-start: 4px;
}

.skipped {
  opacity: 0.6;
}
</style>
