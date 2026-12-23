<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useRoute, useRouter, RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  createListing,
  getDraft,
  rejectDraft,
  releaseDraft,
  removePhoto,
  updateDraft,
  type CheckWarning,
  type Draft,
  type DraftEdit,
  type DuplicateListing,
} from '@/api/studio'
import type { Finding } from '@/api/listings'
import { findingMessage } from '@/core/listings/findings'
import { listingCsv, listingText } from './listingText'
import { errorMessageKey, applyApiError } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'

/**
 * A draft listing next to the note it came from (architecture §6.1). Staff edit, then press Save (which also runs the
 * checks and duplicate search and prepares the text to copy); a draft they don't want is deleted from the list. Facts
 * the note doesn't state stay empty and marked; Save waits for the required ones. BaytReel can't publish to the agency's site yet, so nothing is written to the
 * synced listings: the result stays here as text to copy and a CSV row.
 */
const props = defineProps<{
  /** Set when the draft is shown inside New listing; otherwise the id comes from the route. */
  draftId?: string
  /** Inside New listing: no back link and no source card (the note is the input beside it). */
  embedded?: boolean
}>()
const { t, te } = useI18n()
const route = useRoute()
const router = useRouter()
const id = props.draftId ?? String(route.params.id)

const draft = ref<Draft | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const busy = ref(false)
const saved = ref(false)
const language = ref<'en' | 'ar'>('en')
/** What the last Create listing found; cleared when the draft is saved or changed. */
const checks = ref<{ warnings: CheckWarning[]; duplicates: DuplicateListing[] } | null>(null)
const copied = ref(false)

interface Form {
  title: string
  titleAr: string
  dealType: string
  category: string
  location: string
  price: string
  bedrooms: string
  bathrooms: string
  size: string
  floor: string
  payment: string
  descriptionEn: string
  descriptionAr: string
}
const form = reactive<Form>({
  title: '',
  titleAr: '',
  dealType: '',
  category: '',
  location: '',
  price: '',
  bedrooms: '',
  bathrooms: '',
  size: '',
  floor: '',
  payment: '',
  descriptionEn: '',
  descriptionAr: '',
})

const text = (v: unknown) => (v === undefined || v === null ? '' : String(v))

function fill(d: Draft) {
  draft.value = d
  form.title = text(d.title)
  form.titleAr = text(d.titleAr)
  form.dealType = text(d.dealType)
  form.category = text(d.category)
  form.location = text(d.location)
  form.price = text(d.priceAmount)
  form.bedrooms = text(d.attributes.bedrooms)
  form.bathrooms = text(d.attributes.bathrooms)
  form.size = text(d.attributes.size_sqm)
  form.floor = text(d.attributes.floor)
  form.payment = text(d.attributes.payment_terms)
  form.descriptionEn = text(d.descriptionEn)
  form.descriptionAr = text(d.descriptionAr)
}

const writerMessage = computed(() => {
  const code = draft.value?.writerError ?? ''
  return te(`studio.draft.${code}`) ? t(`studio.draft.${code}`) : t('studio.draft.writerFailed')
})
/** A draft can be corrected before and after Create listing; a ready one keeps its required facts. */
const editable = computed(() => draft.value?.status === 'to_review' || draft.value?.status === 'ready')
const ready = computed(() => draft.value?.status === 'ready')
const writing = computed(() => draft.value?.status === 'writing')
/** Required facts empty in the form right now (the server checks what is saved). */
const missing = computed(() => {
  const empty: string[] = []
  if (!form.dealType) empty.push('deal_type')
  if (!form.category.trim()) empty.push('category')
  if (!form.location.trim()) empty.push('location')
  if (!form.price.trim()) empty.push('price_amount')
  return empty
})
const missingText = computed(() =>
  t('studio.draft.missing', {
    fields: missing.value.map((f) => t(`studio.draft.fields.${f}`)).join(t('studio.draft.separator')),
  }),
)

function toEdit(): DraftEdit {
  const attributes: Draft['attributes'] = { ...draft.value?.attributes }
  const numbers: [string, string][] = [
    ['bedrooms', form.bedrooms],
    ['bathrooms', form.bathrooms],
    ['size_sqm', form.size],
    ['floor', form.floor],
  ]
  for (const [name, value] of numbers) {
    if (value.trim() === '') delete attributes[name]
    else attributes[name] = Number(value)
  }
  if (form.payment.trim()) attributes.payment_terms = form.payment.trim()
  else delete attributes.payment_terms
  const price = form.price.trim() === '' ? null : Number(form.price.replace(/,/g, ''))
  return {
    title: form.title || null,
    titleAr: form.titleAr || null,
    dealType: form.dealType || null,
    category: form.category || null,
    location: form.location || null,
    priceAmount: price,
    attributes,
    descriptionEn: form.descriptionEn || null,
    descriptionAr: form.descriptionAr || null,
  }
}

async function run<T>(work: () => Promise<T>): Promise<T | undefined> {
  errorKey.value = null
  fieldErrors.value = {}
  busy.value = true
  try {
    return await work()
  } catch (e) {
    applyApiError(e, fieldErrors, errorKey)
    return undefined
  } finally {
    busy.value = false
  }
}

/** Save: stores the edits, then checks the draft and marks it ready; only an empty required fact stops it. */
async function create() {
  checks.value = null
  saved.value = false
  if (missing.value.length) {
    errorKey.value = null
    fieldErrors.value = Object.fromEntries(
      missing.value.map((f) => [f === 'deal_type' ? 'dealType' : f === 'price_amount' ? 'priceAmount' : f, 'validation.required']),
    )
    return
  }
  const result = await run(async () => {
    await updateDraft(id, toEdit())
    return createListing(id)
  })
  if (result) {
    fill(result.draft)
    checks.value = { warnings: result.warnings, duplicates: result.duplicates }
    saved.value = true
  }
}

/** Which listing fields each form input stands for, to show a warning next to the input it is about. */
const fieldOf: Record<string, string[]> = {
  dealType: ['deal_type'],
  category: ['category'],
  location: ['location'],
  price: ['price_amount'],
  bedrooms: ['attributes.bedrooms'],
  bathrooms: ['attributes.bathrooms'],
  size: ['attributes.size_sqm'],
  floor: ['attributes.floor'],
  payment: ['attributes.payment_terms'],
  title: ['title'],
  description: ['description'],
}
const placed = new Set(Object.values(fieldOf).flat())

function sentence(w: CheckWarning): string {
  const finding: Finding = {
    id: '',
    listingId: '',
    listingRef: null,
    listingTitle: null,
    checkCode: w.checkCode,
    checkVersion: 1,
    kind: w.kind,
    severity: 'polish',
    source: 'rule',
    field: w.field,
    currentValue: w.currentValue,
    suggestedValue: w.suggestedValue,
    params: w.params,
    confidence: null,
    status: 'open',
    createdAt: '',
  }
  return findingMessage(finding, t, te)
}
/** Warnings for one input, as sentences. */
const warn = (input: string) =>
  (checks.value?.warnings ?? []).filter((w) => w.field && fieldOf[input]?.includes(w.field)).map(sentence)
/** Warnings about no field, or one the form has no input for. */
const generalWarnings = computed(() =>
  (checks.value?.warnings ?? []).filter((w) => !w.field || !placed.has(w.field)).map(sentence),
)
const duplicateText = (d: DuplicateListing) =>
  t('studio.draft.duplicate', {
    listing: t('studio.draft.duplicateListing', { ref: d.ref ?? '', title: d.title ?? '' }).trim(),
  })

const readyText = computed(() => (draft.value ? listingText(draft.value, language.value, t) : ''))

async function copyText() {
  try {
    await navigator.clipboard.writeText(readyText.value)
    copied.value = true
    setTimeout(() => (copied.value = false), 2000)
  } catch {
    // Clipboard can be blocked; the text stays on screen to copy by hand.
  }
}

function downloadCsv() {
  if (!draft.value) return
  // The byte order mark makes Excel read the Arabic as UTF-8.
  const url = URL.createObjectURL(new Blob(['\ufeff', listingCsv(draft.value)], { type: 'text/csv;charset=utf-8' }))
  const link = document.createElement('a')
  link.href = url
  link.download = `listing-${id}.csv`
  link.click()
  URL.revokeObjectURL(url)
}

async function reject() {
  const result = await run(() => rejectDraft(id))
  if (result) await router.push({ name: 'studio-drafts' })
}

async function release() {
  const result = await run(() => releaseDraft(id))
  if (result) {
    loading.value = true
    clearTimeout(timer)
    await load()
  }
}

async function dropPhoto(photoId: string) {
  const done = await run(() => removePhoto(photoId).then(() => true))
  if (done && draft.value) {
    draft.value = { ...draft.value, photos: draft.value.photos.filter((p) => p.id !== photoId) }
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
/** The note is read in the background; check again until the draft is ready. */
async function load() {
  try {
    const d = await getDraft(id)
    // Keep checking while the note is being written.
    if (d.status === 'writing') {
      draft.value = d
      timer = setTimeout(load, 2000)
    } else {
      fill(d)
    }
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
}

onMounted(load)
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <section class="draft">
    <RouterLink v-if="!embedded" :to="{ name: 'studio-drafts' }" class="back" data-test="draft-back">
      <AppIcon name="back" small flip />{{ t('studio.draft.back') }}
    </RouterLink>
    <p v-if="errorKey && !draft" class="error-text" role="alert" data-test="draft-load-error">
      {{ t(errorKey) }}
    </p>
    <p v-else-if="loading" class="muted">…</p>
    <div v-else-if="draft" class="split" :class="{ single: embedded }">
      <div v-if="!embedded || draft.photos.length" class="card source">
        <b v-if="!embedded">{{ t('studio.draft.noteLabel') }}</b>
        <span v-if="!embedded" class="untrusted"><AppIcon name="shield" small />{{ t('studio.draft.noteBadge') }}</span>
        <blockquote v-if="draft.note && !embedded" dir="auto" data-test="draft-note">{{ draft.note }}</blockquote>
        <template v-if="draft.voiceNote && !embedded">
          <b>{{ t('studio.draft.voiceNote') }}</b>
          <audio :src="draft.voiceNote.url" controls data-test="draft-audio"></audio>
          <template v-if="draft.transcript">
            <span class="untrusted"><AppIcon name="shield" small />{{ t('studio.draft.noteBadgeVoice') }}</span>
            <blockquote dir="auto" data-test="draft-transcript">{{ draft.transcript }}</blockquote>
          </template>
        </template>
        <template v-if="draft.photos.length">
          <b>{{ t('studio.draft.photos') }}</b>
          <ul class="photos" data-test="draft-photos">
            <li v-for="p in draft.photos" :key="p.id" class="photo">
              <img :src="p.url" alt="" />
              <button
                v-if="editable"
                type="button"
                class="x"
                :aria-label="t('studio.draft.removePhoto')"
                data-test="draft-photo-remove"
                @click="dropPhoto(p.id)"
              >×</button>
            </li>
          </ul>
        </template>
      </div>

      <div class="edit">
        <p v-if="writing" class="banner banner-sea" data-test="draft-writing">
          <AppIcon name="clock" />{{ t('studio.draft.writing') }}
        </p>
        <template v-else>
          <p v-if="ready" class="banner banner-ok" data-test="draft-ready">
            <AppIcon name="check" />{{ t('studio.draft.ready') }}
          </p>
          <RouterLink
            v-if="ready"
            :to="{ name: 'studio-post-new', params: { draftId: draft.id } }"
            class="btn"
            data-test="draft-make-post"
          >
            <AppIcon name="image" small />{{ t('studio.social.make') }}
          </RouterLink>
          <ul v-if="checks && (checks.duplicates.length || generalWarnings.length)" class="checks" data-test="draft-checks">
            <li v-for="d in checks.duplicates" :key="d.listingId" class="notice warn" data-test="draft-duplicate">
              {{ duplicateText(d) }}
              <RouterLink :to="{ path: `/listings/${d.listingId}` }">{{ d.ref ?? d.title }}</RouterLink>
            </li>
            <li v-for="(m, i) in generalWarnings" :key="i" class="notice warn" data-test="draft-warning">{{ m }}</li>
          </ul>
          <p v-if="draft.status === 'rejected'" class="banner" data-test="draft-rejected">
            {{ t('studio.draft.rejected') }}
          </p>
          <div v-else-if="draft.status === 'held'" class="card stack" data-test="draft-held">
            <p class="banner"><AppIcon name="alert" />{{ t('studio.draft.held', { from: draft.senderEmail ?? '' }) }}</p>
            <p v-if="errorKey" class="error-text" role="alert" data-test="draft-error">{{ t(errorKey) }}</p>
            <div class="actions">
              <button type="button" class="btn btn-danger" :disabled="busy" data-test="draft-discard" @click="reject">{{ t('studio.draft.discard') }}</button>
              <span class="grow"></span>
              <button type="button" class="btn btn-primary" :disabled="busy" data-test="draft-release" @click="release">{{ t('studio.draft.release') }}</button>
            </div>
          </div>
          <template v-else>
            <p v-if="draft.writerFailed" class="banner" data-test="draft-writer-failed">
              <AppIcon name="alert" />{{ writerMessage }}
            </p>
            <details v-if="draft.writerDetail" class="muted small" data-test="draft-writer-detail">
              <summary>{{ t('studio.draft.details') }}</summary>
              <bdi dir="ltr">{{ draft.writerDetail }}</bdi>
            </details>
            <p v-if="missing.length" class="banner" data-test="draft-missing">
              <AppIcon name="alert" />{{ missingText }}
            </p>
          </template>

          <form v-if="draft.status !== 'held'" class="card stack" novalidate data-test="draft-form" @submit.prevent="create">
            <fieldset class="stack" :disabled="!editable || busy">
              <div class="form-grid">
                <div class="field">
                  <label for="dealType">{{ t('studio.draft.dealType') }}</label>
                  <select id="dealType" v-model="form.dealType" class="input" data-test="f-dealType">
                    <option value="">{{ t('studio.draft.choose') }}</option>
                    <option value="sale">{{ t('studio.draft.sale') }}</option>
                    <option value="rent">{{ t('studio.draft.rent') }}</option>
                  </select>
                  <p v-if="fieldErrors.dealType" class="error-text">{{ t(fieldErrors.dealType) }}</p>
                  <p v-for="(m, i) in warn('dealType')" :key="i" class="notice warn" data-test="warn-dealType">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="category">{{ t('studio.draft.category') }}</label>
                  <input id="category" v-model="form.category" class="input" :class="{ blank: !form.category }" data-test="f-category" />
                  <p v-if="fieldErrors.category" class="error-text">{{ t(fieldErrors.category) }}</p>
                  <p v-for="(m, i) in warn('category')" :key="i" class="notice warn" data-test="warn-category">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="location">{{ t('studio.draft.location') }}</label>
                  <input id="location" v-model="form.location" class="input" :class="{ blank: !form.location }" data-test="f-location" />
                  <p v-if="fieldErrors.location" class="error-text">{{ t(fieldErrors.location) }}</p>
                  <p v-for="(m, i) in warn('location')" :key="i" class="notice warn" data-test="warn-location">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="price">{{ t('studio.draft.price') }}</label>
                  <input id="price" v-model="form.price" class="input" dir="ltr" inputmode="numeric" :class="{ blank: !form.price }" :aria-invalid="fieldErrors.priceAmount ? 'true' : undefined" data-test="f-price" />
                  <p v-if="fieldErrors.priceAmount" class="error-text">{{ t(fieldErrors.priceAmount) }}</p>
                  <p v-for="(m, i) in warn('price')" :key="i" class="notice warn" data-test="warn-price">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="bedrooms">{{ t('studio.draft.bedrooms') }}</label>
                  <input id="bedrooms" v-model="form.bedrooms" class="input" dir="ltr" inputmode="numeric" data-test="f-bedrooms" />
                  <p v-for="(m, i) in warn('bedrooms')" :key="i" class="notice warn" data-test="warn-bedrooms">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="bathrooms">{{ t('studio.draft.bathrooms') }}</label>
                  <input id="bathrooms" v-model="form.bathrooms" class="input" dir="ltr" inputmode="numeric" data-test="f-bathrooms" />
                  <p v-for="(m, i) in warn('bathrooms')" :key="i" class="notice warn" data-test="warn-bathrooms">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="size">{{ t('studio.draft.size') }}</label>
                  <input id="size" v-model="form.size" class="input" dir="ltr" inputmode="numeric" data-test="f-size" />
                  <p v-for="(m, i) in warn('size')" :key="i" class="notice warn" data-test="warn-size">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="floor">{{ t('studio.draft.floor') }}</label>
                  <input id="floor" v-model="form.floor" class="input" dir="ltr" inputmode="numeric" data-test="f-floor" />
                  <p v-for="(m, i) in warn('floor')" :key="i" class="notice warn" data-test="warn-floor">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="payment">{{ t('studio.draft.payment') }}</label>
                  <input id="payment" v-model="form.payment" class="input" data-test="f-payment" />
                  <p v-for="(m, i) in warn('payment')" :key="i" class="notice warn" data-test="warn-payment">{{ m }}</p>
                </div>
              </div>
              <p v-if="fieldErrors.attributes" class="error-text">{{ t(fieldErrors.attributes) }}</p>

              <nav class="tabs" role="tablist">
                <button type="button" role="tab" class="tab" :aria-selected="language === 'en'" data-test="lang-en" @click="language = 'en'">{{ t('studio.draft.english') }}</button>
                <button type="button" role="tab" class="tab" :aria-selected="language === 'ar'" data-test="lang-ar" @click="language = 'ar'">{{ t('studio.draft.arabic') }}</button>
              </nav>
              <template v-if="language === 'en'">
                <div class="field">
                  <label for="title">{{ t('studio.draft.title_en') }}</label>
                  <input id="title" v-model="form.title" class="input" dir="ltr" data-test="f-title" />
                  <p v-for="(m, i) in warn('title')" :key="i" class="notice warn" data-test="warn-title">{{ m }}</p>
                </div>
                <div class="field">
                  <label for="descEn">{{ t('studio.draft.description') }}</label>
                  <textarea id="descEn" v-model="form.descriptionEn" class="input" dir="ltr" data-test="f-descEn"></textarea>
                  <p v-for="(m, i) in warn('description')" :key="i" class="notice warn" data-test="warn-description">{{ m }}</p>
                </div>
              </template>
              <template v-else>
                <div class="field">
                  <label for="titleAr">{{ t('studio.draft.title_ar') }}</label>
                  <input id="titleAr" v-model="form.titleAr" class="input" dir="rtl" data-test="f-titleAr" />
                </div>
                <div class="field">
                  <label for="descAr">{{ t('studio.draft.description') }}</label>
                  <textarea id="descAr" v-model="form.descriptionAr" class="input" dir="rtl" data-test="f-descAr"></textarea>
                </div>
              </template>
            </fieldset>

            <p v-if="errorKey" class="error-text" role="alert" data-test="draft-error">{{ t(errorKey) }}</p>
            <p v-if="saved && !errorKey" class="notice" data-test="draft-saved">{{ t('studio.draft.saved') }}</p>
            <InfoTip v-if="ready" data-test="draft-ready-hint" :text="t('studio.draft.readyHint')" />
            <div v-if="editable" class="actions">
              <span class="grow"></span>
              <button type="submit" class="btn btn-primary" :disabled="busy" data-test="draft-save">{{ t('studio.draft.save') }}</button>
            </div>
          </form>

          <div v-if="ready" class="card stack" data-test="draft-listing-text">
            <b>{{ t('studio.draft.listingText') }}</b>
            <nav class="tabs" role="tablist">
              <button type="button" role="tab" class="tab" :aria-selected="language === 'en'" data-test="text-en" @click="language = 'en'">{{ t('studio.draft.english') }}</button>
              <button type="button" role="tab" class="tab" :aria-selected="language === 'ar'" data-test="text-ar" @click="language = 'ar'">{{ t('studio.draft.arabic') }}</button>
            </nav>
            <pre class="listing-text" :dir="language === 'ar' ? 'rtl' : 'ltr'" data-test="draft-text">{{ readyText }}</pre>
            <div class="actions">
              <button type="button" class="btn" data-test="draft-copy" @click="copyText">
                <AppIcon name="copy" small />{{ copied ? t('studio.draft.copied') : t('studio.draft.copy') }}
              </button>
              <button type="button" class="btn" data-test="draft-csv" @click="downloadCsv">
                <AppIcon name="download" small />{{ t('studio.draft.downloadCsv') }}
              </button>
            </div>
          </div>
        </template>
      </div>
    </div>
  </section>
</template>

<style scoped>
.draft {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.back {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: var(--sea);
  text-decoration: none;
}

.split {
  display: flex;
  flex-direction: column;
  gap: 14px;
  inline-size: 100%;
  max-inline-size: 60rem;
  margin-inline: auto;
}

/* The note is a compact strip above the form, never a column of its own. */
.source {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 8px;
  padding-block: 12px;
}

.source blockquote {
  display: -webkit-box;
  -webkit-line-clamp: 4;
  line-clamp: 4;
  -webkit-box-orient: vertical;
  overflow: hidden;
}

.edit {
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-inline-size: 0;
}

.edit :deep(.stack),
.edit :deep(fieldset) {
  grid-template-columns: minmax(0, 1fr);
  min-inline-size: 0;
}

.edit .input,
.edit select,
.edit textarea {
  inline-size: 100%;
  box-sizing: border-box;
}

.edit textarea {
  min-block-size: 9rem;
  resize: vertical;
}

.untrusted {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: var(--soft);
  font-size: 13px;
}

blockquote {
  margin: 0;
  padding: 10px 12px;
  border-inline-start: 3px solid var(--line);
  background: var(--bg);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.form-grid {
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 10.5rem), 1fr));
}

fieldset {
  display: grid;
  min-inline-size: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.photos {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

@media (max-width: 520px) {
  .form-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

.photo {
  position: relative;
  display: grid;
  place-items: center;
  inline-size: 72px;
  block-size: 56px;
  overflow: hidden;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--bg);
}

.photo img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.x {
  position: absolute;
  inset-block-start: 2px;
  inset-inline-end: 2px;
  inline-size: 22px;
  block-size: 22px;
  border: 0;
  border-radius: 50%;
  background: color-mix(in srgb, var(--ink) 70%, transparent);
  color: #fff;
  line-height: 1;
  cursor: pointer;
}

/* A fact the note didn't give is hatched so it stands out (product design). Not `.empty`: that is the global empty-state box. */
.input.blank {
  background-image: repeating-linear-gradient(
    135deg,
    transparent 0 6px,
    color-mix(in srgb, var(--amber) 12%, transparent) 6px 12px
  );
}

.warn {
  color: var(--amber);
}

.checks {
  display: flex;
  flex-direction: column;
  gap: 6px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.listing-text {
  margin: 0;
  padding: 10px 12px;
  border-inline-start: 3px solid var(--line);
  background: var(--bg);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  font: inherit;
}

.actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.grow {
  flex: 1;
}
</style>
