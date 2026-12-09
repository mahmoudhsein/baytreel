<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { IssueGroup } from '@/api/fix'
import type { Finding } from '@/api/listings'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatNumber } from '@/core/format'
import { fieldLabel, findingAction, findingMessage, isPart } from '@/core/listings/findings'
import FindingTags from '@/core/listings/FindingTags.vue'

/**
 * One issue group on the review home: what the check looks for, how many listings it found, one real
 * before and after from the agency's own listings, and what can be done: review one by one, see the
 * listings, or approve them all where bulk approval allows (confirmed rule fixes; likely ones once
 * the team has approved a sample one by one).
 */
const props = defineProps<{ group: IssueGroup; canBulk: boolean; busy: boolean }>()
const emit = defineEmits<{ approveAll: [] }>()

const { t, te, locale } = useI18n()
const confirming = ref(false)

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

const bulk = computed(() => props.group.bulk)
const sampleLeft = computed(() => Math.max(0, bulk.value.sampleNeeded - bulk.value.sampleDecided))
const canApproveAll = computed(() => props.canBulk && bulk.value.unlocked && bulk.value.count > 0)
const action = computed(() =>
  findingAction({ kind: props.group.kind, suggestedValue: props.group.example.suggestedValue }),
)
const icon = computed(() => (action.value === 'fix' ? 'check' : 'search'))
const n = (value: number) => formatNumber(value, locale.value)
</script>

<template>
  <article class="card group" :data-test="`group-${group.kind}-${group.checkCode}`">
    <header class="row head">
      <span :class="['icon', action]"><AppIcon :name="icon" small /></span>
      <div class="titles">
        <h4>{{ name }}</h4>
        <p v-if="about" class="muted small">{{ about }}</p>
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
        <FindingTags :action="action" :severity="group.severity" />
        {{ t('fix.overview.inListings', { n: n(group.listings) }, group.listings) }}
      </span>
      <span class="spacer"></span>
      <RouterLink
        :to="{ name: 'fix-listings', query: { action, code: group.checkCode } }"
        class="btn btn-small btn-ghost"
        :data-test="`see-${group.checkCode}`"
      >
        {{ t('fix.overview.seeListings') }}
      </RouterLink>
      <button
        v-if="canApproveAll && !confirming"
        type="button"
        class="btn btn-small"
        :disabled="busy"
        :data-test="`approve-all-${group.checkCode}`"
        @click="confirming = true"
      >
        <AppIcon name="check" small />{{ t('fix.overview.approveAll', { n: n(bulk.count) }) }}
      </button>
      <RouterLink
        v-if="group.checkCode === 'near_duplicate'"
        :to="{ name: 'fix-duplicates' }"
        class="btn btn-small btn-primary"
      >
        {{ t('fix.review.openDuplicates') }}<AppIcon name="arrow" small class="arrow" />
      </RouterLink>
      <RouterLink
        v-else
        :to="{ name: 'fix-group', params: { kind: group.kind, code: group.checkCode } }"
        class="btn btn-small btn-primary"
        :data-test="`review-${group.checkCode}`"
      >
        {{ t('fix.overview.reviewOne') }}<AppIcon name="arrow" small class="arrow" />
      </RouterLink>
    </footer>

    <div v-if="confirming" class="confirm" role="group" data-test="confirm">
      <p class="small">
        {{
          group.kind === 'likely'
            ? t('fix.overview.confirmLikely', {
                n: n(bulk.count),
                approved: n(bulk.sampleApproved),
                decided: n(bulk.sampleDecided),
              })
            : t('fix.overview.confirmSure', { n: n(bulk.count) })
        }}
      </p>
      <div class="row wrap actions">
        <button
          type="button"
          class="btn btn-small btn-ok"
          :disabled="busy"
          data-test="confirm-yes"
          @click="((confirming = false), emit('approveAll'))"
        >
          <AppIcon name="check" small />{{ t('fix.overview.confirmYes', { n: n(bulk.count) }) }}
        </button>
        <button type="button" class="btn btn-small btn-ghost" @click="confirming = false">
          {{ t('admin.cancel') }}
        </button>
      </div>
    </div>
    <p
      v-else-if="bulk.mode === 'after_sample' && !bulk.unlocked && bulk.count > 0"
      class="hint lock"
      data-test="unlock-hint"
    >
      <template v-if="sampleLeft > 0">
        {{ t('fix.overview.unlockHint', { left: n(sampleLeft) }) }}
        <template v-if="bulk.sampleDecided > 0">
          {{
            t('fix.overview.sampleSoFar', {
              approved: n(bulk.sampleApproved),
              decided: n(bulk.sampleDecided),
            })
          }}
        </template>
      </template>
      <template v-else>{{ t('fix.overview.sampleLow') }}</template>
    </p>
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

.titles h4 {
  margin: 0;
  font-size: 16px;
}

.titles p {
  margin: 2px 0 0;
}

.count {
  flex: none;
  padding: 2px 10px;
  border-radius: 999px;
  background: var(--line2);
  font-size: 14px;
  font-weight: 700;
}

.example {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 10px 12px;
  border-radius: var(--radius-sm);
  background: var(--bg);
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

.confirm {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 12px;
  border-inline-start: 4px solid var(--ok);
  border-radius: var(--radius-sm);
  background: var(--ok-tint);
}

.confirm p {
  margin: 0;
}

.actions {
  gap: 6px;
}

.lock {
  margin: 0;
}
</style>
