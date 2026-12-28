<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { decide, undoDecision, type DecisionAction, type Proposal } from '@/api/fix'
import type { Finding } from '@/api/listings'
import { errorMessageKey, applyApiError } from '@/api/errors'
import ListingThumb from '@/core/listings/ListingThumb.vue'
import AppIcon from '@/core/components/AppIcon.vue'
import InfoTip from '@/core/components/InfoTip.vue'
import { formatDateTime } from '@/core/format'
import {
  fieldLabel,
  findingAction,
  findingMessage,
  isPart,
} from '@/core/listings/findings'
import { displayValue, fieldEditor } from '@/core/listings/fieldValues'

/**
 * One finding with what to do about it (architecture §5): approve the suggestion, edit then
 * approve, or reject; verify findings (no suggestion) are checked or dismissed. A decision can be
 * undone until it is exported; after that it is final here.
 */
const props = defineProps<{
  finding: Finding
  proposal: Proposal | null
  canDecide: boolean
  /** The check's name, shown once above the description (the one-by-one review). */
  title?: string
}>()

const emit = defineEmits<{
  decided: [proposal: Proposal]
  undone: [findingId: string]
}>()

const { t, te, locale } = useI18n()

const mode = ref<'idle' | 'edit'>('idle')
const value = ref('')
const busy = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})

const isDuplicate = computed(() => props.finding.checkCode === 'near_duplicate')
// Fix: there is a value to apply. Check: a person looks (no value is suggested).
const isVerify = computed(() => findingAction(props.finding) === 'check')
const resolved = computed(() => props.finding.status === 'resolved')
// A photo can't be typed in: its findings are approved or rejected, never edited.
const canEdit = computed(() => !!props.finding.field && props.finding.field !== 'photos')
// Now/Proposed only when there is something to compare: a suggestion, a decision or an edit.
const showDiff = computed(
  () =>
    !!props.finding.field &&
    (mode.value === 'edit' ||
      props.finding.suggestedValue != null ||
      props.proposal?.newValue != null),
)
// Cover findings store photo URLs, not user-facing text. Keep the image intact for comparison.
const isPhoto = computed(() => props.finding.field === 'photos' || props.finding.checkCode === 'shared_cover_photo')
const proposedPhoto = computed(() => props.proposal ? props.proposal.newValue : props.finding.suggestedValue)
const photoSource = (url: string | null | undefined) =>
  url && (/^https?:\/\//i.test(url) || /^\/(?!\/)/.test(url)) ? url : null

// A change to a piece of a field ("200sqm" → "200 m²"); an empty value removes that piece.
const part = computed(() => isPart(props.finding))
const shown = (value: string | null | undefined) =>
  displayValue(props.finding.field, value ?? null, t, te)
const proposedText = computed(() => {
  const value = props.proposal ? props.proposal.newValue : props.finding.suggestedValue
  if (value === '' && part.value) return t('fix.review.removeText')
  return shown(value) || t('fix.review.noSuggestion')
})
const field = computed(() => fieldLabel(props.finding.field, t, te))
/** A dropdown for choices, a number box for numbers, text otherwise: structured fields can't take a typo. */
const editor = computed(() => fieldEditor(props.finding.field ?? '', t, te))

function startEdit() {
  value.value = props.finding.suggestedValue ?? props.finding.currentValue ?? ''
  // A dropdown starts on a value it offers, so what is shown is what gets saved.
  if (
    editor.value.kind === 'choice' &&
    !editor.value.options.some((o) => o.value === value.value.toLowerCase())
  )
    value.value = ''
  else if (editor.value.kind === 'choice') value.value = value.value.toLowerCase()
  fieldErrors.value = {}
  mode.value = 'edit'
}

async function send(action: DecisionAction, extra: { value?: string } = {}) {
  busy.value = true
  errorKey.value = null
  fieldErrors.value = {}
  try {
    const proposal = await decide(props.finding.id, { action, ...extra })
    mode.value = 'idle'
    emit('decided', proposal)
  } catch (error) {
    applyApiError(error, fieldErrors, errorKey)
  } finally {
    busy.value = false
  }
}

async function undo() {
  busy.value = true
  errorKey.value = null
  try {
    await undoDecision(props.finding.id)
    emit('undone', props.finding.id)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    busy.value = false
  }
}

const statusBadge = computed(() => {
  const p = props.proposal
  if (!p) return null
  if (p.status === 'rejected')
    return { cls: '', text: isVerify.value ? t('fix.review.dismissed') : t('fix.review.rejected') }
  return {
    cls: 'badge-ok',
    text: isVerify.value ? t('fix.review.followUp') : t('fix.review.approved'),
  }
})

const decidedLine = computed(() => {
  const p = props.proposal
  if (!p) return ''
  const when = formatDateTime(p.decidedAt, locale.value)
  return p.decidedByName ? t('fix.review.decidedBy', { name: p.decidedByName, when }) : when
})
</script>

<template>
  <div :class="['finding', { done: !!proposal || resolved }]" :data-test="`finding-${finding.id}`">
    <div v-if="(field && !title) || statusBadge || proposal?.exported || resolved" class="row wrap head">
      <span v-if="field && !title" class="muted small">{{ field }}</span>
      <span class="spacer"></span>
      <span v-if="statusBadge" :class="['badge', statusBadge.cls]" data-test="status">
        <AppIcon v-if="statusBadge.cls" name="check" small />{{ statusBadge.text }}
      </span>
      <span v-if="proposal?.exported" class="badge badge-sea" data-test="exported">{{
        t('fix.review.exported')
      }}</span>
      <span v-else-if="resolved" class="badge" data-test="status">{{
        t('fix.review.resolved')
      }}</span>
    </div>
    <h3 v-if="title" class="title" data-test="finding-title">{{ title }}</h3>
    <div class="row message-row">
      <component :is="title ? 'span' : 'strong'" class="message" :class="{ plain: !!title }">{{
        findingMessage(finding, t, te)
      }}</component>
      <InfoTip v-if="isVerify && !isDuplicate" :text="t('fix.review.checkWhy')" />
    </div>

    <div v-if="isPhoto && (finding.currentValue || proposedPhoto)" class="diff photo-diff">
      <div class="old" data-test="current-cover">
        <small>{{ t('fix.review.currentCover') }}</small>
        <ListingThumb :src="photoSource(finding.currentValue)" large contain
          :alt="t('fix.review.currentCover')" :fallback-label="t('fix.review.photoUnavailable')" />
      </div>
      <div v-if="proposedPhoto" class="new" data-test="proposed-cover">
        <small>{{ t('fix.review.proposedCover') }}</small>
        <ListingThumb :src="photoSource(proposedPhoto)" large contain
          :alt="t('fix.review.proposedCover')" :fallback-label="t('fix.review.photoUnavailable')" />
      </div>
    </div>

    <div v-else-if="!isPhoto && showDiff" class="diff">
      <div class="old">
        <small
          >{{ t('fix.review.current')
          }}<template v-if="part"> · {{ t('fix.review.inField', { field }) }}</template></small
        >
        <bdi dir="auto" class="value">{{
          shown(finding.currentValue) || t('listings.emptyValue')
        }}</bdi>
      </div>
      <div class="new">
        <small>{{
          proposal?.status === 'edited' ? t('fix.review.edited') : t('fix.review.proposedChange')
        }}</small>
        <template v-if="mode === 'edit'">
          <select
            v-if="editor.kind === 'choice'"
            v-model="value"
            class="input select"
            :aria-label="t('fix.review.newValue', { field })"
            :aria-invalid="!!fieldErrors.value"
            data-test="edit-value"
          >
            <option value="" disabled>{{ t('fix.review.choose') }}</option>
            <option v-for="option in editor.options" :key="option.value" :value="option.value">
              {{ option.label }}
            </option>
          </select>
          <input
            v-else-if="editor.kind === 'number'"
            v-model="value"
            class="input num"
            type="text"
            inputmode="numeric"
            dir="ltr"
            :aria-label="t('fix.review.newValue', { field })"
            :aria-invalid="!!fieldErrors.value"
            data-test="edit-value"
          />
          <textarea
            v-else-if="editor.multiline"
            v-model="value"
            class="input"
            rows="2"
            dir="auto"
            :aria-label="t('fix.review.newValue', { field })"
            :aria-invalid="!!fieldErrors.value"
            data-test="edit-value"
          />
          <input
            v-else
            v-model="value"
            class="input"
            dir="auto"
            :aria-label="t('fix.review.newValue', { field })"
            :aria-invalid="!!fieldErrors.value"
            data-test="edit-value"
          />
          <span v-if="fieldErrors.value" class="error-text">{{ t(fieldErrors.value) }}</span>
          <span
            v-if="editor.kind === 'number'"
            :class="['small', fieldErrors.value ? 'error-text' : 'muted']"
            >{{
              finding.field === 'price_amount'
                ? t('fix.review.priceHint')
                : t('fix.review.numberHint')
            }}</span
          >
        </template>
        <bdi v-else dir="auto" class="value">{{ proposedText }}</bdi>
      </div>
    </div>

    <p v-if="proposal" class="muted small decided" data-test="decided">
      {{ decidedLine }}
    </p>

    <p v-if="errorKey" class="error-text" role="alert">{{ t(errorKey) }}</p>

    <!-- A near-duplicate is decided for its whole group, side by side. -->
    <div v-if="isDuplicate" class="row wrap actions">
      <RouterLink
        :to="{ name: 'fix-duplicates', query: { group: finding.params?.group } }"
        class="btn"
        data-test="open-duplicates"
      >
        {{ t('fix.review.openDuplicates') }}
      </RouterLink>
    </div>
    <div v-else-if="canDecide && !resolved && !proposal?.exported" class="row wrap actions">
      <template v-if="proposal">
        <button
          type="button"
          class="btn"
          :disabled="busy"
          data-test="undo"
          @click="undo"
        >
          {{ t('fix.review.undo') }}
        </button>
      </template>
      <template v-else-if="mode === 'edit'">
        <button
          type="button"
          class="btn btn-primary"
          :disabled="busy"
          data-test="save-edit"
          @click="send('edit', { value })"
        >
          <AppIcon name="check" small />{{ t('fix.review.saveApprove') }}
        </button>
        <button type="button" class="btn" @click="mode = 'idle'">
          {{ t('admin.cancel') }}
        </button>
      </template>
      <template v-else-if="isVerify">
        <button
          type="button"
          class="btn btn-primary"
          :disabled="busy"
          data-test="still-ok"
          @click="send('reject')"
        >
          {{ t('fix.review.stillOk') }}
        </button>
        <button
          v-if="canEdit"
          type="button"
          class="btn"
          :disabled="busy"
          data-test="edit"
          @click="startEdit"
        >
          {{ t('fix.review.editField') }}
        </button>
      </template>
      <template v-else>
        <button
          type="button"
          class="btn btn-primary"
          :disabled="busy"
          data-test="approve"
          @click="send('approve')"
        >
          <AppIcon name="check" small />{{ t('fix.review.fix') }}
        </button>
        <button
          v-if="canEdit"
          type="button"
          class="btn"
          :disabled="busy"
          data-test="edit"
          @click="startEdit"
        >
          {{ t('fix.review.edit') }}
        </button>
        <button
          type="button"
          class="btn btn-danger"
          :disabled="busy"
          data-test="reject"
          @click="send('reject')"
        >
          {{ t('fix.review.reject') }}
        </button>
      </template>
    </div>
  </div>
</template>

<style scoped>
.finding {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding-block: 12px;
  border-block-end: 1px solid var(--line2);
}

.finding.done {
  opacity: 0.75;
}

.head {
  gap: 6px;
}

.message {
  font-weight: 600;
}

.title {
  margin: 0;
  font-size: 18px;
}

.message.plain {
  color: var(--soft);
  font-weight: 400;
}

.message-row {
  gap: 6px;
  align-items: center;
}

.why,
.decided {
  margin: 0;
}

.diff {
  display: grid;
  grid-template-columns: 1fr;
  gap: 8px;
}

@media (min-width: 620px) {
  .diff {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

.diff > div {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 8px 10px;
  border-radius: var(--radius-sm);
  overflow-wrap: anywhere;
}

.diff small {
  color: var(--soft);
  font-size: 12px;
  font-weight: 600;
}

.old {
  background: var(--coral-tint);
}

.old .value {
  color: var(--coral);
}

.new {
  border-inline-start: 3px solid var(--ok);
  background: var(--ok-tint);
}

.new .value {
  color: var(--ok);
  font-weight: 600;
}

/* Lines removed from a description keep their line breaks. */
.value {
  white-space: pre-line;
}

.actions {
  gap: 6px 14px;
  align-items: center;
}
</style>
